using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Caddy.Dns;
using Caddy.Proxy;

namespace Caddy.Tests;

/// <summary>The call log of a provider account: what was done in words-code, ok or an error code, bounded, and nothing secret or sensitive in it.</summary>
public sealed class ProviderCallLogTests : IClassFixture<TestDb>
{
    private readonly TestDb _t; private readonly FakeDns _dns = new();
    private ProviderCallLog _calls = null!; private IDnsClient _client = null!; private DnsAccount _account = null!; private Guid _provider;

    public ProviderCallLogTests(TestDb t) { _t = t; }

    private async Task Setup()
    {
        _t.SkipIfMissing();
        await _t.Db.ExecAsync("truncate ddns_jobs, dns_changes, routes, domains, dns_providers cascade", default);
        var store = new ProxyStore(_t.Db, new SecretBox(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        _provider = (await store.CreateProviderAsync("main", "12345", "", "SECRETKEY", "SECRETPASS")).Value.Id;
        _calls = new ProviderCallLog(_t.Db); _client = new LoggedDnsClient(_dns, _calls);
        _account = new DnsAccount(_provider, "12345", "", "SECRETKEY", "SECRETPASS", true);
    }

    /// <summary>The account's calls, newest first, as the provider page reads them.</summary>
    private async Task<List<ProviderCallView>> ListAsync(int limit, CancellationToken ct) =>
        await _t.Db.QueryAsync("select at, what, domain_name, ok, error_code, duration_ms from dns_provider_calls where provider_id = $1 order by id desc limit $2",
            r => new ProviderCallView(r.Time(0), r.GetString(1), r.TextOrNull(2), r.GetBoolean(3), r.TextOrNull(4), r.GetInt32(5)), ct, _provider, limit);

    [Fact]
    public async Task Reads_and_writes_are_logged_newest_first_with_the_purpose_and_no_secret()
    {
        await Setup();
        await _client.ExclusiveAsync<bool>(_account, async c => { await c.RecordsAsync(_account, "example.com", default); await c.UpdateAsync(_account, "example.com", [new RecordOp(RecordOpKind.Create, null, new DnsRecord(null, "x", "TXT", null, "sensitive-value"))], default); return true; }, default);
        ProviderCallLog.Purpose.Value = "ddns";
        await _client.RecordsAsync(_account, "example.com", default);
        ProviderCallLog.Purpose.Value = null;
        var list = await ListAsync(50, default);
        Assert.Equal(["ddns.check", "records.write", "records.read"], list.Select(x => x.What).ToArray());
        Assert.All(list, x => { Assert.True(x.Ok); Assert.Equal("example.com", x.Domain); Assert.True(x.DurationMs >= 0); });
        var all = await _t.Db.ScalarAsync<string>("select string_agg(c::text, ' ') from dns_provider_calls c", default);
        Assert.DoesNotContain("SECRET", all!); Assert.DoesNotContain("sensitive-value", all!);
    }

    [Fact]
    public async Task A_failed_call_and_a_failed_login_carry_their_error_code()
    {
        await Setup();
        _dns.Failure = new Error(ErrorKind.Failed, "dns.login_failed", "x");
        Assert.False((await _client.ExclusiveAsync<bool>(_account, _ => Task.FromResult<Result<bool>>(true), default)).Ok);
        _dns.Failure = new Error(ErrorKind.Failed, "dns.unreachable", "x");
        await _client.RecordsAsync(_account, "example.com", default);
        var list = await ListAsync(50, default);
        Assert.Equal([("records.read", false, "dns.unreachable"), ("login.failed", false, "dns.login_failed")], list.Select(x => (x.What, x.Ok, x.ErrorCode)).ToArray());
    }

    [Fact]
    public async Task At_most_two_hundred_calls_are_kept_per_account_the_oldest_go()
    {
        await Setup();
        for (var i = 0; i < ProviderCallLog.MaxPerAccount + 5; i++) await _calls.RecordAsync(_provider, "records.read", "d" + i + ".example", true, null, 1);
        var list = await ListAsync(1000, default);
        Assert.Equal(ProviderCallLog.MaxPerAccount, list.Count);
        Assert.Equal("d204.example", list[0].Domain); Assert.Equal("d5.example", list[^1].Domain);
        Assert.Single(await ListAsync(1, default));
    }
}
