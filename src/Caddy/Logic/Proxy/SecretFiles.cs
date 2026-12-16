using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace Caddy.Proxy;

/// <summary>
/// The secret files of the DNS module (section 5): the only place a provider secret exists unencrypted. Written by temp file and rename, mode 0440, in the
/// directory the proxy mounts read-only. Files of providers that are gone are removed.
/// </summary>
public sealed class SecretFiles(ProxyStore store, Caddy.Gate.GateService gate) : ISecretFiles
{
    public async Task<Result<SecretSync>> SyncAsync(Snapshot data, ProxySettings settings, CancellationToken ct, bool readOnly = false)
    {
        var dir = settings.SecretDirectory;
        var previous = new Dictionary<string, string?>(StringComparer.Ordinal);   // what the files held before this sync (null = there was none)
        var marker = Path.Combine(dir, PendingMarker);
        var pendingBefore = false;   // an earlier apply wrote files and died before the load: Caddy has not read them
        try
        {
            if (!readOnly) Directory.CreateDirectory(dir);
            pendingBefore = File.Exists(marker);
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            // only Netcup: the proxy's own module needs its keys; every other kind is done by the app, so its keys never reach the folder the proxy reads
            foreach (var provider in data.Providers.Where(p => p.Kind == ConfigBuilder.NetcupKind && data.Domains.Any(d => d.Enabled && d.DnsProviderId == p.Id)))
            {
                if (await store.SecretAsync(provider.Id, ct) is not { } secret) return Fail(dir, previous, pendingBefore, new Error(ErrorKind.Failed, "secrets.unreadable", $"The secret of provider '{provider.Label}' cannot be read."));
                if (readOnly)
                {
                    if (!Same(dir, ConfigBuilder.SecretName(provider.Id, "KEY"), secret.ApiKey) || !Same(dir, ConfigBuilder.SecretName(provider.Id, "PASS"), secret.ApiPassword)) return new Error(ErrorKind.Conflict, "secrets.would_change", "A secret file would change.");
                    continue;
                }
                Write(dir, ConfigBuilder.SecretName(provider.Id, "KEY"), secret.ApiKey, wanted, previous);
                Write(dir, ConfigBuilder.SecretName(provider.Id, "PASS"), secret.ApiPassword, wanted, previous);
            }
            // the gate's secret, only while some protected route is switched on (then the proxy reads it at every request)
            var domainsOn = data.Domains.Where(d => d.Enabled).Select(d => d.Id).ToHashSet();
            if (data.Routes.Any(r => r.Enabled && r.Protected && domainsOn.Contains(r.DomainId)))
            {
                if (readOnly) { if (!Same(dir, "GATE_SECRET", await gate.SecretAsync(ct))) return new Error(ErrorKind.Conflict, "secrets.would_change", "A secret file would change."); }
                else Write(dir, "GATE_SECRET", await gate.SecretAsync(ct), wanted, previous);
            }
            if (readOnly) return new SecretSync(false, _ => Task.CompletedTask, _ => Task.CompletedTask);   // nothing was written, and no file nobody names is deleted either
            var stale = Directory.EnumerateFiles(dir).Where(f => IsOurs(Path.GetFileName(f)) && !wanted.Contains(Path.GetFileName(f))).ToList();
            return new SecretSync(previous.Count > 0 || stale.Count > 0 || pendingBefore,
                _ => { Restore(dir, previous); if (!pendingBefore) RemoveMarker(dir); return Task.CompletedTask; },   // a marker from an earlier apply stays: those files are still not loaded
                _ => { foreach (var f in stale) File.Delete(f); if (stale.Count > 0) SyncDirectory(dir); RemoveMarker(dir); return Task.CompletedTask; });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail(dir, previous, pendingBefore, new Error(ErrorKind.Failed, "secrets.write_failed", e.Message));
        }
    }

    private static bool Same(string dir, string name, string value) { var path = Path.Combine(dir, name); return File.Exists(path) && File.ReadAllText(path) == value; }

    /// <summary>Written before the first file of a sync and removed when the apply ends (restored, or sealed): while it exists some file may be one Caddy has not loaded, so the next apply loads again.</summary>
    internal const string PendingMarker = ".secrets-pending";

    private static void RemoveMarker(string dir) { var path = Path.Combine(dir, PendingMarker); if (File.Exists(path)) File.Delete(path); }

    private static bool IsOurs(string name) => name.StartsWith("DNSP_", StringComparison.Ordinal) || name == "GATE_SECRET";

    /// <summary>A sync that stops half way puts back what it had changed.</summary>
    private static Error Fail(string dir, Dictionary<string, string?> previous, bool pendingBefore, Error error) { try { Restore(dir, previous); if (!pendingBefore) RemoveMarker(dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the original error is the one to report */ } return error; }

    private static void Restore(string dir, Dictionary<string, string?> previous)
    {
        foreach (var (name, content) in previous)
        {
            var path = Path.Combine(dir, name);
            if (content is null) { if (File.Exists(path)) File.Delete(path); }
            else Replace(dir, name, content);
        }
        if (previous.Count > 0) SyncDirectory(dir);
    }

    private static void Write(string dir, string name, string value, HashSet<string> wanted, Dictionary<string, string?> previous)
    {
        wanted.Add(name);
        var path = Path.Combine(dir, name);
        var before = File.Exists(path) ? File.ReadAllText(path) : null;
        if (before == value) return;
        if (previous.Count == 0) File.WriteAllText(Path.Combine(dir, PendingMarker), "");   // before the first change, so a death after it is remembered
        previous[name] = before;
        Replace(dir, name, value);
        SyncDirectory(dir);
    }

    /// <summary>Temp file, written and flushed to disk, then renamed over the old one. A temp file left by an earlier failure (read-only, 0440) is removed first, or it would block the write.</summary>
    internal static void Replace(string dir, string name, string value)
    {
        var path = Path.Combine(dir, name);
        var temp = path + ".tmp";
        if (File.Exists(temp)) File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;   // 0640 while it is written, 0440 when it is in place
        using (var fs = new FileStream(temp, options)) { fs.Write(System.Text.Encoding.UTF8.GetBytes(value)); fs.Flush(flushToDisk: true); }
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        File.Move(temp, path, overwrite: true);
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] private static extern int fsync(int fd);
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)] private static extern int close(int fd);

    /// <summary>Flushes the directory entry (the rename) to disk. Best effort on other systems.</summary>
    internal static void SyncDirectory(string dir)
    {
        if (!OperatingSystem.IsLinux()) return;
        var fd = open(dir, 0 /* O_RDONLY */);
        if (fd < 0) return;
        try { fsync(fd); } finally { close(fd); }
    }
}
