using Caddy.Proxy;
using Microsoft.Extensions.Hosting;

namespace Caddy.Dns;

/// <summary>
/// Fills the DNS lists the domain pages show, so nobody has to press "Read again" after a restart: shortly after the start it reads the list of each domain that has a provider, one after another, then again every six hours,
/// and once for a domain that is new or has another name or provider (seen at the next look, a minute at most). Read only. At most as many domains as lists are held. A provider that fails is written to the log once, with the code only,
/// and asked again at the next round, six hours later (a refused login asked again and again can lock an account); one that could not be reached is asked again after a quarter of an hour.
/// </summary>
public sealed class DnsListBackground(DnsService dns, ProxyStore store, TimeProvider clock, ILogger<DnsListBackground> log, TimeSpan? startAfter = null) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(6), Look = TimeSpan.FromMinutes(1), Soon = TimeSpan.FromMinutes(15), StartAfter = TimeSpan.FromSeconds(15);

    /// <summary>What was tried last for a domain: with which provider and name, when, whether it failed, and whether it was only out of reach. Its own note, not the held lists: a list that was evicted is not read again before its round.</summary>
    private readonly Dictionary<Guid, (Guid Provider, string Name, DateTimeOffset At, bool Failed, bool Away)> _tried = [];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(startAfter ?? StartAfter, stop);
            while (!stop.IsCancellationRequested)
            {
                try { await RoundAsync(stop); }
                catch (Exception e) when (!stop.IsCancellationRequested) { log.LogWarning("The DNS lists could not be looked at: {Code}", e.GetType().Name); }
                await Task.Delay(Look, stop);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One look: reads what is due, one domain after another.</summary>
    public async Task RoundAsync(CancellationToken ct)
    {
        var all = await store.DomainsAsync(ct);
        foreach (var d in all.Where(d => d.DnsProviderId is not null && !DnsRules.InParentZone(d, all)).OrderBy(d => d.Name, StringComparer.Ordinal).Take(DnsService.ListedDomains))
        {
            var known = _tried.TryGetValue(d.Id, out var last) && last.Provider == d.DnsProviderId && last.Name == d.Name;
            if (known && clock.GetUtcNow() - last.At < (last.Away ? Soon : Every)) continue;
            string? code;
            try
            {
                var read = await dns.RecordsCachedAsync(d.Id, refresh: true, ct);      // the provider's lock and timeout, the same way "Read again" goes
                code = read.Ok ? null : read.Error!.Code;
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { code = e.GetType().Name; }
            if (code is not null && !(known && last.Failed)) log.LogWarning("The DNS list of a domain could not be read: {Code}", code);
            _tried[d.Id] = (d.DnsProviderId!.Value, d.Name, clock.GetUtcNow(), code is not null, code == "dns.unreachable");
        }
    }
}
