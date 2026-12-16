using Base.Core;

namespace Caddy.Dns;

/// <summary>The one <see cref="IDnsClient"/> the app registers: it hands every call to the client of the account's kind (netcup, cloudflare, desec, hetzner, ionos). A kind with no client is an error, not a guess.</summary>
public sealed class DnsClientRouter(IReadOnlyDictionary<string, IDnsClient> clients) : IDnsClient
{
    public DnsClientRouter() : this(new Dictionary<string, IDnsClient>
    {
        [DnsKinds.Netcup] = new NetcupClient(), [DnsKinds.Cloudflare] = new CloudflareClient(), [DnsKinds.Desec] = new DesecClient(), [DnsKinds.Hetzner] = new HetznerClient(), [DnsKinds.Ionos] = new IonosClient(),
    }) { }

    private bool Pick(DnsAccount account, out IDnsClient client) => clients.TryGetValue(account.Kind, out client!);

    public Task<Result<ZoneInfo>> ZoneAsync(DnsAccount account, string domain, CancellationToken ct) =>
        Pick(account, out var c) ? c.ZoneAsync(account, domain, ct) : Task.FromResult<Result<ZoneInfo>>(DnsErrors.Fail("dns.unknown_kind"));
    public Task<Result<DnsRecord[]>> RecordsAsync(DnsAccount account, string domain, CancellationToken ct) =>
        Pick(account, out var c) ? c.RecordsAsync(account, domain, ct) : Task.FromResult<Result<DnsRecord[]>>(DnsErrors.Fail("dns.unknown_kind"));
    public Task<Result<DnsRecord[]>> UpdateAsync(DnsAccount account, string domain, IReadOnlyList<RecordOp> ops, CancellationToken ct) =>
        Pick(account, out var c) ? c.UpdateAsync(account, domain, ops, ct) : Task.FromResult<Result<DnsRecord[]>>(DnsErrors.Fail("dns.unknown_kind"));
    public Task<Result<T>> ExclusiveAsync<T>(DnsAccount account, Func<IDnsClient, Task<Result<T>>> work, CancellationToken ct) =>
        Pick(account, out var c) ? c.ExclusiveAsync(account, work, ct) : Task.FromResult<Result<T>>(DnsErrors.Fail("dns.unknown_kind"));
}
