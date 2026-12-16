using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Caddy.Apps;

/// <summary>
/// The extra entry of the install file (ARCHITECTURE.md, section 16). JulOS's installer writes <c>install.json</c> into the data folder; the base reads it at its start and refuses a file with anything but its own members, so Caddy takes its entry
/// <c>"setup": {"name", "key_hash"}</c> out first (before the base starts), keeps it in a small file of its own until the migrations are done, and then makes the one grant. A file without the entry is not touched. The hash and the name are never logged.
/// </summary>
public sealed class SetupSeed(string dataDir, AppStore apps, SetupStore setups, ILogger<SetupSeed> log)
{
    public const string FileName = "install.json", KeptName = "setup-grant.json", Member = "setup";
    public const int MaxFileBytes = 4096;

    private string InstallPath => Path.Combine(dataDir, FileName);
    private string KeptPath => Path.Combine(dataDir, KeptName);

    /// <summary>Before the base starts: takes the entry out of the install file (the rest stays for the base, or the file goes when nothing else is in it) and keeps it for <see cref="CreateAsync"/>. Never throws.</summary>
    public void Take()
    {
        try
        {
            var info = new FileInfo(InstallPath);
            if (!info.Exists || info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.Directory) || info.Length is 0 or > MaxFileBytes) return;   // not ours: the base judges it
            var text = File.ReadAllText(InstallPath);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(Member, out var entry)) return;

            if (SetupRules.ParseEntry(entry) is { } parsed) WriteSecret(KeptPath, JsonSerializer.Serialize(new { name = parsed.Name, key_hash = Convert.ToHexStringLower(parsed.KeyHash) }));
            else log.LogWarning("The setup entry of {File} is refused: it is not a name and a key hash.", FileName);

            var rest = doc.RootElement.EnumerateObject().Where(p => p.Name != Member).ToList();
            if (rest.Count == 0) { File.Delete(InstallPath); return; }
            WriteSecret(InstallPath, "{" + string.Join(",", rest.Select(p => JsonSerializer.Serialize(p.Name) + ":" + p.Value.GetRawText())) + "}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log.LogWarning("The setup entry of {File} could not be taken out ({Kind}).", FileName, e.GetType().Name);
        }
    }

    /// <summary>After the migrations: makes the grant, once. Only an instance without a domain, without a setup and without a grant of this name gets it. The kept file goes whatever happens. Never throws.</summary>
    public async Task CreateAsync(CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(KeptPath)) return;
            (string Name, byte[] Hash)? entry = null;
            try
            {
                using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(KeptPath, ct));
                entry = SetupRules.ParseEntry(doc.RootElement);
            }
            finally { File.Delete(KeptPath); }
            if (entry is not { } e) return;
            if (await setups.DomainCountAsync(ct) > 0) { log.LogWarning("The setup grant of {File} is not made: this instance has a domain already.", FileName); return; }
            if (!await apps.CreateSetupAsync(e.Name, e.Hash, ct)) log.LogWarning("The setup grant of {File} is not made: a grant with that name or key exists.", FileName);
            else log.LogInformation("The setup grant was made from {File}.", FileName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("The setup grant could not be made ({Kind}).", ex.GetType().Name);
        }
    }

    /// <summary>Written next to the target and moved over it, mode 0600 (the file may hold a code of the base's).</summary>
    private static void WriteSecret(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
    }
}
