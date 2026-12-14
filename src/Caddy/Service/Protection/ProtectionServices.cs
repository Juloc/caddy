using Base.Core;
using Base.Service;
using Base.Web.Settings;
using Caddy.Protection;
using Caddy.Proxy;
using Caddy.Shield;

namespace Caddy.Services;

// Protection and the lists (sections 10 and 12). All of it lists addresses (personal data), so reading too needs the administrator (SEC-03). stopgap: Op.Execute over the stores that own their connections, see ProxyServices.cs.

/// <summary>The status of protection; it also reads the live configuration (outside): does it have the guard at all? (an old apply, or a hand edit, could have removed it: then no block holds and the page must say so).</summary>
[Tool(Main = true)]
public sealed class ReadProtection(ProtectionService protection, IProxyGateway gateway) : Service<None, ProtectionStatus>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.read", Area.Admin);
    protected override async ValueTask<Result<ProtectionStatus>> Run(Call<None> c)
    {
        var status = await protection.StatusAsync(c.Ct);
        var live = await gateway.ReadConfigAsync(c.Ct);
        return status with { GuardLive = live.Ok && live.Value.Trim() != "null" ? live.Value.Contains("caddy_ui_guard", StringComparison.Ordinal) : null };
    }
}

[Tool]
public sealed class ReadProtectionSpan(ProtectionService protection) : Service<PeriodIn, ProtectionSpanView>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.read", Area.Admin);
    protected override async ValueTask<Result<ProtectionSpanView>> Run(Call<PeriodIn> c) =>
        await protection.SpanAsync(c.In.Period ?? "", c.Ct) is { } v ? v : Error.Invalid("protection.period", "Unknown span.");
}

public sealed record BlockLists(IReadOnlyList<BlockView> Active, Page<BlockView> History, long ActiveTotal);

[ServiceEndpoint("GET", "/api/blocks")]
[Tool(Main = true)]
public sealed class ReadBlocks(BlockService blocks) : Service<PageIn, BlockLists>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.read", Area.Admin);
    protected override async ValueTask<Result<BlockLists>> Run(Call<PageIn> c)
    {
        var (active, history) = await blocks.ListAsync(c.In.Request, c.Ct, activeLimit: 100);
        return new BlockLists(active, history, await blocks.ActiveTotalAsync(c.Ct));
    }
}

/// <summary>A block by hand; refused for the address the person is using right now.</summary>
[ServiceEndpoint("POST", "/api/blocks")]
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class CreateBlock(BlockService blocks) : Service<BlockIn, BlockView>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous };
    // the refusal "you block yourself" needs the address the request came from (after the proxy headers): c.Client.Ip
    protected override async ValueTask<Result<BlockView>> Run(Call<BlockIn> c) =>
        await blocks.CreateManualAsync(c.In.Address, c.In.Reason, c.In.Minutes, System.Net.IPAddress.TryParse(c.Client.Ip, out var ip) ? ip : null, c.UserId, c.Caller.Name, c.Ct, c.In.Forever == true);
}

[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class ReleaseBlock(BlockService blocks) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin);
    protected override async ValueTask<Result<None>> Run(Call<ById> c) => await blocks.ReleaseAsync(c.In.Id, c.Ct) ? default(None) : Error.NotFound();
}

/// <summary>"Rückgängig" of a release (the message after it): the block runs again.</summary>
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class ReopenBlock(BlockService blocks) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin);
    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var result = await blocks.ReopenAsync(c.In.Id, c.Ct);
        if (!result.Ok) return result.Error!;
        return result.Value ? default(None) : Error.NotFound();
    }
}

[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class TrustBlockedAddress(BlockService blocks) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<None>> Run(Call<ById> c) => await blocks.TrustAsync(c.In.Id, "after a block", c.Ct) ? default(None) : Error.NotFound();
}

/// <summary>A load of the configuration creates the guard anew and so clears the blocks the limiter made by itself (they live in the proxy's memory). A call to the proxy: Execute.</summary>
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class ReloadLimiter(IProxyGateway gateway) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin);
    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        var live = await gateway.ReadConfigAsync(c.Ct);
        if (!live.Ok) return live.Error!;
        if (live.Value.Trim() == "null") return Error.Conflict("protection.no_config", "The proxy has no configuration to reload.");
        var r = await gateway.LoadAsync(live.Value, force: true, c.Ct);
        return r.Outcome == LoadOutcome.Loaded ? default(None) : Error.Conflict("protection.reload_failed", "The proxy did not take the configuration again.");
    }
}

public sealed record TrustedList(IReadOnlyList<TrustedView> Items);

[Tool]
public sealed class ReadTrusted(BlockService blocks) : Service<None, TrustedList>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.read", Area.Admin);
    protected override async ValueTask<Result<TrustedList>> Run(Call<None> c) => new TrustedList(await blocks.TrustedAsync(c.Ct));
}

[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class AddTrusted(BlockService blocks) : Service<TrustedIn, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<None>> Run(Call<TrustedIn> c)
    {
        var r = await blocks.AddTrustedAsync(c.In.Address, c.In.Note, c.Ct);
        return r.Ok ? default(None) : r.Error!;
    }
}

[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class RemoveTrusted(BlockService blocks) : Service<AddressIn, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin);
    protected override async ValueTask<Result<None>> Run(Call<AddressIn> c) => await blocks.RemoveTrustedAsync(c.In.Address ?? "", c.Ct) ? default(None) : Error.NotFound();
}

// ---------- shield: block lists and countries

public sealed record ShieldView(IReadOnlyList<ShieldListView> Lists, ShieldCountryView Country, IReadOnlyList<CatalogEntry> Catalog, IReadOnlyList<string> Continents, bool DevFixtures, bool ApplyBlocked, int AbroadPaths = 0);

[ServiceEndpoint("GET", "/api/shield")]
[Tool]
public sealed class ReadShield(ShieldService shield, ShieldApplier applier, SettingRules rules) : Service<None, ShieldView>
{
    public override ServiceInfo Info => new(Op.Read, "shield.read", Area.Admin);
    protected override async ValueTask<Result<ShieldView>> Run(Call<None> c)
    {
        // everything the status needs travels in ONE trip over the request's connection (the first read of a list that is not in memory yet takes its networks with it)
        var batch = c.Sql.Batch();
        var reads = shield.AddReads(batch);
        var abroad = batch.Add("select count(*)::int from routes r join domains d on d.id = r.domain_id where r.enabled and d.enabled and r.abroad_path is not null and not r.home_only", r => r.GetInt32(0));   // the paths the country rule lets a POST through
        await batch.RunAsync(c.Ct);
        var s = await shield.StatusAsync(reads, rules, c.Ct);
        return new ShieldView(s.Lists, s.Country, s.Catalog, s.Continents, s.DevFixtures, applier.Blocked, abroad.Items.FirstOrDefault());
    }
}

/// <summary>"Update now": the same fetch as the daily one, at most once an hour per source (without waiting when the development fixtures are used); new data is applied by the applier. A fetch from outside: Execute.</summary>
[ServiceEndpoint("POST", "/api/shield/refresh")]
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class RefreshShield(ShieldService shield, ShieldApplier applier) : Service<None, ShieldView>
{
    public override ServiceInfo Info => new(Op.Execute, "shield.write", Area.Admin);
    protected override async ValueTask<Result<ShieldView>> Run(Call<None> c)
    {
        var lists = await shield.RefreshListsAsync(true, c.Ct);
        var country = await shield.CountriesForceOkAsync(c.Ct) ? await shield.RefreshCountriesAsync(c.Ct) : false;
        if (lists.Count > 0 || country == true) applier.Poke();
        var s = await shield.StatusAsync(c.Ct);
        return new ShieldView(s.Lists, s.Country, s.Catalog, s.Continents, s.DevFixtures, applier.Blocked);
    }
}

public sealed record CountryOf(string? Country);

/// <summary>Which country an address is in (the owner can ask about any address; used by the page and the smoke test).</summary>
[ServiceEndpoint("GET", "/api/shield/country")]
[Tool]
public sealed class LookupCountry : Service<AddressIn, CountryOf>
{
    public override ServiceInfo Info => new(Op.Execute, "shield.read", Area.Admin);
    protected override ValueTask<Result<CountryOf>> Run(Call<AddressIn> c) => ValueTask.FromResult<Result<CountryOf>>(new CountryOf(CountryLookup.Of(c.In.Address)));
}
