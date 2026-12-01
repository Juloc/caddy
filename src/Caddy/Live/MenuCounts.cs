using Base.Data;
using Base.Service;
using Base.Ui;
using Caddy.Services;
using Npgsql;

namespace Caddy.Live;

/// <summary>
/// The badges of the menu on EVERY page, from memory (the base's <see cref="IMenuBadges"/>: the shell asks for each place on each page, so it may not wait or touch the database). Four counts are kept current from Caddy's own events:
/// the certificates that run out (and those in trouble), the DDNS jobs that need a look, the blocks of the last day. How they are filled: at the start of the app by <see cref="MenuCountsBackground"/> (until then no badge shows, never a wrong one);
/// again when something says it changed (a committed write or the end of an apply: the proxy's <c>Touched</c> event, the protection's live view, a block made or released: <see cref="Poke"/>, at most once in a few seconds); once a minute for what
/// nobody tells (a certificate that comes closer, a block that ages out of the last day); and by every read of the overview, which has the numbers anyway (<see cref="Update"/>). A person who may not open a place gets no badge for it (the shell filters the places first).
/// </summary>
public sealed class MenuCounts(NpgsqlDataSource db, TimeProvider clock) : IMenuBadges
{
    private sealed record Counts(int CertsExpiring, int CertsCritical, int JobsTrouble, int NewBlocks);

    private volatile Counts? _counts;
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Whether the counts were read at least once.</summary>
    public bool Known => _counts is not null;

    /// <summary>The numbers of a read of the overview are the newest there are.</summary>
    public void Update(OverviewData d) => _counts = new Counts(d.CertsExpiring, d.CertsCritical, d.JobsTrouble, d.NewBlocks);

    /// <summary>Something changed: the counts are read again soon (many pokes are one read).</summary>
    public void Poke() { try { _wake.Release(); } catch (SemaphoreFullException) { /* one is waiting already */ } }

    internal Task<bool> WaitAsync(TimeSpan limit, CancellationToken stop) => _wake.WaitAsync(limit, stop);

    /// <summary>The same statements and rules as the overview's read, on a connection of their own (a background service has no request).</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var certs = await db.QueryAsync($"select {DomainQueries.CertColumns} from certificate_checks c order by c.subject limit {ReadOverview.CertRows}", DomainQueries.Cert, ct);
        var settings = await db.QueryAsync(DomainQueries.SettingsSql, DomainQueries.Setting, ct);
        var (warn, critical) = DomainQueries.Days(settings);
        var rows = certs.Select(x => DomainQueries.Row(x, now, warn, critical)).ToList();
        var expiring = rows.Count(r => r.State is Caddy.Proxy.CertificateRules.Warning or Caddy.Proxy.CertificateRules.Critical or Caddy.Proxy.CertificateRules.Expired);
        var critic = rows.Count(r => r.State is Caddy.Proxy.CertificateRules.Critical or Caddy.Proxy.CertificateRules.Expired);
        var jobs = (await db.QueryAsync(ReadOverview.JobCountsSql, r => (int)r.GetInt64(1), ct))[0];
        var blocks = (await db.QueryAsync(ReadOverview.BlockCountsSql, r => (int)r.GetInt64(1), ct, now, now.AddHours(-24)))[0];
        _counts = new Counts(expiring, critic, jobs, blocks);
    }

    /// <summary>Domains: a mark when a certificate is in trouble or a DDNS job needs a look, else the number of certificates that run out. Protection: a dot while there is a block of the last day.</summary>
    public MenuBadge For(Place place, Caller caller)
    {
        if (_counts is not { } c) return MenuBadge.None;
        return place.Path switch
        {
            "/domains" => c.CertsCritical > 0 || c.JobsTrouble > 0 ? MenuBadge.Mark : MenuBadge.Of(c.CertsExpiring),
            "/protection" => c.NewBlocks > 0 ? MenuBadge.Dot : MenuBadge.None,
            _ => MenuBadge.None,
        };
    }
}

/// <summary>Reads the counts once at the start, then whenever something pokes it or a minute has passed. A failed read keeps the old counts (the next try is a minute away at the most).</summary>
public sealed class MenuCountsBackground(MenuCounts counts, ILogger<MenuCountsBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await counts.RefreshAsync(stop); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "The counts of the menu's badges could not be read"); }
            try
            {
                await counts.WaitAsync(TimeSpan.FromMinutes(1), stop);      // a poke or a minute
                await Task.Delay(TimeSpan.FromSeconds(3), stop);            // and never more often than every few seconds, however many pokes there were
            }
            catch (OperationCanceledException) { return; }
        }
    }
}
