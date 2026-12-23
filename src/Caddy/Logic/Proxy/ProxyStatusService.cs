using Base.Core;

namespace Caddy.Proxy;


public sealed record ProxyStatusPlus(ProxyStatus Status, int Routes, int Domains, int AppRoutes = 0);
public sealed record ProxyStatus(bool Reachable, Guid? LiveRevisionId, DateTimeOffset? AppliedAt, int PendingChanges, bool Drift, string Banner, IReadOnlyList<Change> Changes, CertificateSummary Certificates, int DdnsTrouble, bool ConfigBehind = false);
public sealed record PreviewResult(string Digest, IReadOnlyList<Change> Changes, IReadOnlyList<Warning> Warnings, IReadOnlyList<DiffLine> Diff, bool Drift, bool LiveReadable, bool LiveEmpty = false);
public sealed record RevisionView(Revision Revision, IReadOnlyList<RevisionStep> Steps);

/// <summary>The status of the proxy (what the page "Overview" shows): the live configuration, the record, what waits, certificates, DDNS. Several queries and one call to the proxy.</summary>
public sealed class ProxyStatusService(ProxyStore data, RevisionStore revisions, IProxyGateway gateway, CertificateService certificates, Caddy.Dns.DdnsRunner ddns, ConfigFreshness? freshness = null)
{
    public async Task<ProxyStatusPlus> ComputeAsync(CancellationToken ct)
    {
        var read = await gateway.ReadConfigAsync(ct);
        var live = await revisions.LiveAsync(ct);
        var liveData = live is { RevisionId: { } dataOf, Adopt: false } ? await revisions.DataAsync(dataOf, ct) : null;      // what LiveDataAsync answers, without asking for the live state a second time
        var current = await data.SnapshotAsync(ct);
        var drift = read.Ok && live.Digest is not null && !(read.Value.Trim() == "null") && Canonical.Digest(Canonical.Normalize(read.Value)) != live.Digest;
        var latest = (await revisions.ListAsync(new PageRequest(1, null), ct)).Items.FirstOrDefault();
        var banner = Banner(latest?.State, LiveEmpty(read, live.Digest));
        var applied = live.RevisionId is { } id ? (await revisions.FindAsync(id, ct))?.AppliedAt : null;
        var changes = Changes.Compute(liveData, current);
        var status = new ProxyStatus(read.Ok, live.RevisionId, applied, changes.Count, drift, banner, changes, await certificates.SummaryAsync(ct, current), (await ddns.JobsAsync(ct)).Count(j => j.State is "uncertain" or "flapping" or "stopped" or "changed_elsewhere" or "error"),
            freshness?.Behind(live.Digest) == true && changes.Count == 0 && !drift);
        return new ProxyStatusPlus(status, current.Routes.Count, current.Domains.Count, current.Routes.Count(r => r.MadeBy is not null));
    }

    /// <summary>The proxy answers but runs nothing although a revision is live: a new Caddy without its saved state (a move, a lost volume). Not drift (nothing foreign
    /// runs), but nothing is served either: the overview says so and offers to load the live revision again (found when the owner's server moved, 2026-11-28).</summary>
    public static bool LiveEmpty(Result<string> read, string? liveDigest) => read.Ok && liveDigest is not null && ApplyEngine.IsEmpty(read.Value);

    /// <summary>The state the overview shows above everything: a failed or unknown apply first, then an empty proxy.</summary>
    public static string Banner(string? latestState, bool liveEmpty) => latestState switch { "failed" => "failed", "unknown" => "unknown", _ => liveEmpty ? "empty" : "none" };
}
