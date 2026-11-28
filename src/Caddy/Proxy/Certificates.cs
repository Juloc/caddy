using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Base.Core;
using Microsoft.Extensions.Hosting;
using Base.Data;
using Npgsql;

namespace Caddy.Proxy;

/// <summary>What the proxy served for one name at the time of a check.</summary>
public sealed record CertificateInfo(string? Issuer, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, IReadOnlyList<string> Names, string? Error);

public sealed record CertificateRow(string Subject, IReadOnlyList<string> Covers, string State, string? Issuer, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, int? DaysLeft, string? Error, DateTimeOffset? CheckedAt);
public sealed record CertificateSummary(int Warning, int Critical, int Missing);

/// <summary>The pure rules of the certificate list: does a served certificate cover a name, and what state is it in (ARCHITECTURE.md, milestone 1, "Domains and certificates").</summary>
public static class CertificateRules
{
    public const string Ok = "ok", Warning = "warning", Critical = "critical", Expired = "expired", Missing = "missing";

    /// <summary>The name a TLS handshake asks with for a subject: a wildcard is asked with a made-up name directly below it.</summary>
    public static string ProbeHost(string subject) => subject.StartsWith("*.", StringComparison.Ordinal) ? "caddy-probe" + subject[1..] : subject;

    /// <summary>Does a certificate with these names cover the host? A wildcard covers one label only.</summary>
    public static bool Covers(IEnumerable<string> names, string host)
    {
        host = host.ToLowerInvariant();
        foreach (var n in names.Select(x => x.ToLowerInvariant()))
        {
            if (n == host) return true;
            if (n.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(n[1..], StringComparison.Ordinal) && !host[..^(n.Length - 1)].Contains('.') && host.Length > n.Length - 1) return true;
        }
        return false;
    }

    public static string State(CertificateInfo? info, string subject, DateTimeOffset now, int warnDays, int criticalDays)
    {
        if (info is null || info.Error is not null || info.NotAfter is null) return Missing;
        if (!Covers(info.Names, ProbeHost(subject))) return Missing;   // the proxy answered with another name's certificate: none for this one yet
        if (info.NotAfter <= now) return Expired;
        var days = (info.NotAfter.Value - now).TotalDays;
        return days <= criticalDays ? Critical : days <= warnDays ? Warning : Ok;
    }

    public static int? DaysLeft(DateTimeOffset? notAfter, DateTimeOffset now) => notAfter is { } n ? (int)Math.Floor((n - now).TotalDays) : null;
}

public interface ICertificateProbe { Task<CertificateInfo> ProbeAsync(string probeAddress, string sni, CancellationToken ct); }

/// <summary>A TLS handshake to the proxy's HTTPS port with the name as SNI; the certificate is read, not judged.</summary>
public sealed class TlsCertificateProbe : ICertificateProbe
{
    public async Task<CertificateInfo> ProbeAsync(string probeAddress, string sni, CancellationToken ct)
    {
        var i = probeAddress.LastIndexOf(':');
        var (host, port) = i > 0 && int.TryParse(probeAddress[(i + 1)..], out var p) ? (probeAddress[..i], p) : (probeAddress, 443);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, cts.Token);
            await using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = sni, RemoteCertificateValidationCallback = (_, _, _, _) => true }, cts.Token);
            if (ssl.RemoteCertificate is null) return new(null, null, null, [], "no certificate");
            using var cert = new X509Certificate2(ssl.RemoteCertificate);
            var names = new List<string>();
            foreach (var ext in cert.Extensions.OfType<X509SubjectAlternativeNameExtension>()) names.AddRange(ext.EnumerateDnsNames());
            return new(cert.Issuer, cert.NotBefore.ToUniversalTime(), cert.NotAfter.ToUniversalTime(), names, null);
        }
        catch (Exception e) when (e is System.Security.Authentication.AuthenticationException or IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(null, null, null, [], e.Message.Length > 300 ? e.Message[..300] : e.Message);
        }
    }
}

/// <summary>The list of certificates: what each name needs, what the proxy really serves, and when it runs out. Checks are stored, so the list costs nothing to open.</summary>
public sealed class CertificateService(NpgsqlDataSource db, ProxyStore store, IProxySettingsSource settings, ICertificateProbe probe, ILogger<CertificateService> log, TimeProvider? clock = null)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private record Stored(string Subject, string? Issuer, DateTimeOffset? NotBefore, DateTimeOffset? NotAfter, string[] Names, string? Error, DateTimeOffset CheckedAt);

    /// <summary>Asks the proxy for every name that has a certificate of its own in the wanted state and stores what it served.</summary>
    public async Task CheckAllAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var s = await settings.ReadAsync(ct);
            var subjects = ConfigBuilder.ManagedNames(await store.SnapshotAsync(ct));
            foreach (var subject in subjects)
            {
                var info = await probe.ProbeAsync(s.ProbeAddress, CertificateRules.ProbeHost(subject), ct);
                await db.ExecAsync(
                    """
                    insert into certificate_checks (subject, probed_host, issuer, not_before, not_after, names, error, checked_at)
                    values ($1, $2, $3, $4, $5, $6, $7, now())
                    on conflict (subject) do update set probed_host = excluded.probed_host, issuer = excluded.issuer, not_before = excluded.not_before, not_after = excluded.not_after,
                      names = excluded.names, error = excluded.error, checked_at = excluded.checked_at
                    """, ct, subject, CertificateRules.ProbeHost(subject), info.Issuer, info.NotBefore, info.NotAfter, info.Names.ToArray(), info.Error);
            }
            await db.ExecAsync("delete from certificate_checks where subject <> all($1)", ct, (object)subjects.ToArray());   // one array parameter (not the argument list)
        }
        finally { Gate.Release(); }
    }

    /// <summary>After an apply: look now, and again a little later, because the proxy orders certificates in the background.</summary>
    public void Trigger()
    {
        _ = Task.Run(async () =>
        {
            foreach (var wait in new[] { 0, 15, 60 })
            {
                try { if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait)); await CheckAllAsync(CancellationToken.None); }
                catch (Exception e) { log.LogWarning(e, "The certificate check failed"); }
            }
        });
    }

    public async Task<List<CertificateRow>> ListAsync(CancellationToken ct)
    {
        var s = await settings.ReadAsync(ct);
        var snapshot = await store.SnapshotAsync(ct);
        var stored = (await db.QueryAsync("select subject, issuer, not_before, not_after, names, error, checked_at from certificate_checks",
            r => new Stored(r.GetString(0), r.TextOrNull(1), r.IsDBNull(2) ? null : r.Time(2), r.IsDBNull(3) ? null : r.Time(3), r.GetFieldValue<string[]>(4), r.TextOrNull(5), r.Time(6)), ct)).ToDictionary(x => x.Subject);
        var now = (clock ?? TimeProvider.System).GetUtcNow();   // CODE-05
        var rows = new List<CertificateRow>();
        foreach (var subject in ConfigBuilder.ManagedNames(snapshot))
        {
            stored.TryGetValue(subject, out var c);
            var info = c is null ? null : new CertificateInfo(c.Issuer, c.NotBefore, c.NotAfter, c.Names, c.Error);
            var state = CertificateRules.State(info, subject, now, s.WarnDays, s.CriticalDays);
            var showCert = state != CertificateRules.Missing && c is not null;
            rows.Add(new CertificateRow(subject, showCert ? c!.Names : [], state, showCert ? c!.Issuer : null, showCert ? c!.NotBefore : null, showCert ? c!.NotAfter : null,
                showCert ? CertificateRules.DaysLeft(c!.NotAfter, now) : null, c?.Error, c?.CheckedAt));
        }
        return rows;
    }

    public async Task<CertificateSummary> SummaryAsync(CancellationToken ct)
    {
        var rows = await ListAsync(ct);
        return new(rows.Count(r => r.State == CertificateRules.Warning), rows.Count(r => r.State is CertificateRules.Critical or CertificateRules.Expired), rows.Count(r => r.State == CertificateRules.Missing));
    }
}

/// <summary>Checks the certificates once after start and then every few hours, so a warning appears without anybody opening the page.</summary>
public sealed class CertificateBackground(CertificateService certificates, ILogger<CertificateBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await certificates.CheckAllAsync(stop); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "The certificate check failed"); }
            try { await Task.Delay(TimeSpan.FromHours(6), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
