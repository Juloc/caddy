using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Apps;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy.Services;

// The owner's side of the apps of the family (the grants: reads too name the key ids, so the administrator). The reads are real reads on the request's connection, the statements in Logic/AppRows.cs; the changes are Execute over the AppStore, which the door the apps
// call (/api/apps/v1) and the worker that applies what the apps asked use as well. The door and the gate's doors stay raw endpoints under their own ApiDoor (SEC-07): their addresses have route values and answer with redirects and cookies, which a
// service endpoint cannot. stopgap: the changes are Op.Execute over the stores that own their connections, see ProxyServices.cs.

/// <summary>A page of the grants with what waits for an apply, and whether the apply of apps is blocked (the running proxy drifted from what the owner applied: nothing is applied for the apps).</summary>
public sealed record AppList(Page<GrantView> Apps, bool Blocked);

/// <summary>One route of an app (or a host it asked for and was refused) in the words of its state.</summary>
public sealed record AppRoute(string Host, bool Protected, string State, string? Reason, DateTimeOffset Since, bool Home = false, string? Upstream = null);

public sealed record AppDetail(GrantView Grant, IReadOnlyList<AppRoute> Routes, bool MoreRoutes, IReadOnlyList<AuditRow> Audit, bool Blocked, int WrongKeyCalls = 0, int NewNamesToday = 0, int ChangesToday = 0);

public sealed record AppDomainChoice(Guid Id, string Name, string Plan);

/// <summary>The grant a form edits (none for a new one) and the domains to choose from.</summary>
public sealed record AppForm(GrantView? Grant, IReadOnlyList<AppDomainChoice> Domains, bool MoreDomains);

public sealed record AppFormQuery(Guid? Id);

/// <summary>The one time the whole key is shown: the key never prints, not even in a log line or a test message.</summary>
public sealed record GrantMade(GrantView Grant, string Key)
{
    public override string ToString() => $"GrantMade {{ Grant = {Grant.Id}, Key = *** }}";
}

public sealed record KeyRotated(string Key, int OverlapMinutes)
{
    public override string ToString() => $"KeyRotated {{ Key = ***, OverlapMinutes = {OverlapMinutes} }}";
}

/// <summary>A page of the grants by label and name with the routes each holds and how many wait: ONE trip however many apps and routes there are.</summary>
[Tool]
public sealed class ReadAppList(AppApplier applier) : Service<PageIn, AppList>
{
    public override ServiceInfo Info => new(Op.Read, "apps.manage", Area.Admin);

    protected override async ValueTask<Result<AppList>> Run(Call<PageIn> c)
    {
        var page = c.In.Request;
        var after = Cursor.TryDecode(page.Cursor, 2, out var parts) ? parts : [null!, null!];
        var batch = c.Sql.Batch();
        var grants = batch.Add(AppRows.Page, AppRows.Grant, after[0], after[1], page.Limit + 1);
        var domains = batch.Add(AppRows.PageDomains, AppRows.Domain, after[0], after[1], page.Limit + 1);
        await batch.RunAsync(c.Ct);
        var byGrant = domains.Items.ToLookup(x => x.Grant, x => x.Domain);
        var rows = grants.Items.Select(x => AppRows.WithDomains(x.Grant, byGrant)).ToList();
        var blocked = grants.Items.Count > 0 && grants.Items[0].AnyWaiting && applier.IsBlocked(grants.Items[0].LiveRevision);
        return new AppList(Page<GrantView>.From(rows, page.Limit, g => Cursor.Encode(g.Label, g.Name)), blocked);
    }
}

/// <summary>A route an app holds, as one statement reads it with what the proxy runs of it and its certificate: the page of the app and the cards of the list read the same columns.</summary>
internal sealed record AppHeld(Guid Grant, AppRouteRow Row, bool? LiveOn, bool? LiveProtected, CertificateInfo? Certificate, bool LiveHome, string? LiveHost, int? LivePort)
{
    private const int N = ProxyStore.RouteColumnCount;

    /// <summary>The select and its joins, without the <c>with live</c> before it and the <c>where</c> after it.</summary>
    public static readonly string Select = $"""
        select {string.Join(", ", ProxyStore.RouteColumns.Split(", ").Select(x => "r." + x))}, r.removal_asked, r.updated_at, (case when r.label = '' then d.name else r.label || '.' || d.name end) as host, l.en, l.pr, c.issuer, c.not_before, c.not_after, c.names, c.error, l.ho, l.uh, l.up, r.made_by as grant_id
        from routes r
        join domains d on d.id = r.domain_id
        left join live l on l.id = r.id::text
        left join lateral (select issuer, not_before, not_after, names, error from certificate_checks k
                           where k.subject = (case when r.label = '' then d.name else r.label || '.' || d.name end) or k.subject = '*.' || d.name
                           order by (k.subject = (case when r.label = '' then d.name else r.label || '.' || d.name end)) desc limit 1) c on true
        """;

    public static AppHeld Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(N + 13), new AppRouteRow(ProxyStore.ReadRoute(r), r.GetString(N + 2), r.GetBoolean(N), r.GetFieldValue<DateTimeOffset>(N + 1)), r.IsDBNull(N + 3) ? null : r.GetBoolean(N + 3), r.IsDBNull(N + 4) ? null : r.GetBoolean(N + 4),
        r.IsDBNull(N + 6) && r.IsDBNull(N + 5) ? null : new CertificateInfo(r.TextOrNull(N + 5), r.IsDBNull(N + 6) ? null : r.GetFieldValue<DateTimeOffset>(N + 6), r.IsDBNull(N + 7) ? null : r.GetFieldValue<DateTimeOffset>(N + 7), r.IsDBNull(N + 8) ? [] : r.GetFieldValue<string[]>(N + 8), r.TextOrNull(N + 9)),
        !r.IsDBNull(N + 10) && r.GetBoolean(N + 10), r.TextOrNull(N + 11), r.IsDBNull(N + 12) ? null : r.GetInt32(N + 12));

    /// <summary>The state of the route in the words of <see cref="AppStates"/>.</summary>
    public (string State, string? Reason)? State(GrantView g, bool blocked, DateTimeOffset now, int warn, int critical)
    {
        var twin = LiveOn is { } on ? Row.Route with { Enabled = on, Protected = LiveProtected ?? false, HomeOnly = LiveHome, UpstreamHost = LiveHost, UpstreamPort = LivePort } : null;
        var valid = CertificateRules.State(Certificate, Row.Host, now, warn, critical) is CertificateRules.Ok or CertificateRules.Warning or CertificateRules.Critical;
        return AppStates.Of(g.Enabled, Row, twin, null, blocked, valid) is { } s ? (s.State, s.Reason) : null;
    }
}

/// <summary>One route on the card of an app: its host and target, the state in the words of <see cref="AppStates"/> and whether the target answers.</summary>
public sealed record AppCardRoute(Guid RouteId, string Host, string? Upstream, string State, string? Reason, Caddy.Proxy.TargetStatus Target);

/// <summary>What the open card of an app shows besides its grant: its first routes, its last calls and how many of its calls were refused.</summary>
public sealed record AppCard(IReadOnlyList<AppCardRoute> Routes, IReadOnlyList<AuditRow> Calls, int Refused);

public sealed record AppCardsQuery(IReadOnlyList<GrantView> Grants);

public sealed record AppCards(IReadOnlyDictionary<Guid, AppCard> ByGrant);

/// <summary>The contents of the cards of a page of apps (routes, last calls, refusals): ONE trip however many apps there are. A page's own view; the keys are not read.</summary>
[NoTool("the apps' access area (keys and rights) is kept from the AI")]
public sealed class ReadAppCards(AppApplier applier, TimeProvider clock, Caddy.Proxy.TargetView targets) : Service<AppCardsQuery, AppCards>
{
    public const int RoutesShown = 5, CallsShown = 4;

    public override ServiceInfo Info => new(Op.Read, "apps.manage", Area.Admin);

    private static readonly string Routes = $"""
        with {AppRows.Live}
        select * from (select x.*, row_number() over (partition by x.grant_id order by x.host, x.grant_id) as n from (
          {AppHeld.Select}
          where r.made_by = any($1::uuid[])) x) y
        where n <= {RoutesShown} order by grant_id, n
        """;

    protected override async ValueTask<Result<AppCards>> Run(Call<AppCardsQuery> c)
    {
        var ids = c.In.Grants.Select(g => g.Id).ToArray();
        var batch = c.Sql.Batch();
        var routes = batch.Add(Routes, AppHeld.Read, ids);
        var calls = batch.Add($"""
            select g.id, a.* from unnest($1::uuid[]) g(id) cross join lateral (
              select id, at, key_id, address, call, host, result from app_audit where grant_id = g.id and result not like 'unauthorized%' order by at desc, id desc limit {CallsShown}) a
            """, r => (Grant: r.GetGuid(0), Call: new AuditRow(r.GetInt64(1), r.GetFieldValue<DateTimeOffset>(2), r.GetString(3), r.GetString(4), r.GetString(5), r.TextOrNull(6), r.GetString(7))), ids);
        var refused = batch.Add("select grant_id, count(*) from app_audit where grant_id = any($1::uuid[]) and (result like 'refused%' or result like 'rate_limited%') group by grant_id", r => (r.GetGuid(0), (int)Math.Min(r.GetInt64(1), int.MaxValue)), ids);
        var revision = batch.Add("select live_revision_id from proxy_state where id = 1", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0));
        var settings = batch.Add(DomainQueries.SettingsSql, DomainQueries.Setting);
        await batch.RunAsync(c.Ct);

        var blocked = applier.IsBlocked(revision.Items.FirstOrDefault());
        var (warn, critical) = DomainQueries.Days(settings.Items);
        var now = clock.GetUtcNow();
        var held = routes.Items.ToLookup(x => x.Grant);
        var last = calls.Items.ToLookup(x => x.Grant, x => x.Call);
        var no = refused.Items.ToDictionary(x => x.Item1, x => x.Item2);
        var cards = new Dictionary<Guid, AppCard>(ids.Length);
        foreach (var g in c.In.Grants)
        {
            var list = new List<AppCardRoute>();
            foreach (var x in held[g.Id])
                if (x.State(g, blocked, now, warn, critical) is { } state)
                    list.Add(new AppCardRoute(x.Row.Route.Id, x.Row.Host, x.Row.Route.UpstreamHost is { } host ? host + ":" + x.Row.Route.UpstreamPort?.ToString(System.Globalization.CultureInfo.InvariantCulture) : null, state.State, state.Reason, targets.Of(x.Row.Route, x.Row.Host, true)));
            cards[g.Id] = new AppCard(list, [.. last[g.Id]], no.GetValueOrDefault(g.Id));
        }
        return new AppCards(cards);
    }
}

/// <summary>One app with its routes in the words of their states, the hosts it was refused, its last calls (not the wrong-key calls: <see cref="AppDetail.WrongKeyCalls" /> counts them, the last 90 days) and the facts the form needs: ONE trip.</summary>
[NoTool("the apps' access area (keys and rights) is kept from the AI")]
public sealed class ReadApp(AppApplier applier, TimeProvider clock) : Service<ById, AppDetail>
{
    public const int MaxRoutes = 100, MaxRefused = 50, MaxCalls = 20;

    public override ServiceInfo Info => new(Op.Read, "apps.manage", Area.Admin);

    private static readonly string Routes = $"""
        with {AppRows.Live}
        {AppHeld.Select}
        where r.made_by = $1
        order by r.created_at, r.id
        limit {MaxRoutes + 1}
        """;

    protected override async ValueTask<Result<AppDetail>> Run(Call<ById> c)
    {
        var batch = c.Sql.Batch();
        var grant = batch.Add(AppRows.One, AppRows.Grant, c.In.Id);
        var domains = batch.Add(AppRows.OneDomains, AppRows.Domain, c.In.Id);
        var routes = batch.Add(Routes, AppHeld.Read, c.In.Id);
        var refused = batch.Add($"select host, reason, at from app_removed where grant_id = $1 order by at desc limit {MaxRefused}", r => new RefusedRow(r.GetString(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2)), c.In.Id);
        var audit = batch.Add($"select id, at, key_id, address, call, host, result from app_audit where grant_id = $1 and result not like 'unauthorized%' order by at desc, id desc limit {MaxCalls}",
            r => new AuditRow(r.GetInt64(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), r.GetString(3), r.GetString(4), r.TextOrNull(5), r.GetString(6)), c.In.Id);
        // a wrong key is written to the grant whose key id it names, so a stranger could fill the list: those calls are counted, never listed
        var wrong = batch.Add("select count(*) from app_audit where grant_id = $1 and result like 'unauthorized%'", r => r.GetInt64(0), c.In.Id);
        // the day's use of the limits, counted as the door counts it (a rolling 24 hours of audit rows; a move takes no new-name slot)
        var today = batch.Add("select count(*) filter (where result in ('created', 'adopted')), count(*) filter (where result in ('created', 'adopted', 'moved', 'changed', 'removing', 'deleted')) from app_audit where grant_id = $1 and at > $2",
            r => (New: r.GetInt64(0), Changes: r.GetInt64(1)), c.In.Id, clock.GetUtcNow() - TimeSpan.FromDays(1));
        var settings = batch.Add(DomainQueries.SettingsSql, DomainQueries.Setting);
        await batch.RunAsync(c.Ct);
        if (grant.Items.Count == 0) return Error.NotFound();

        var read = grant.Items[0];
        var g = AppRows.WithDomains(read.Grant, domains.Items.ToLookup(x => x.Grant, x => x.Domain));
        var blocked = applier.IsBlocked(read.LiveRevision);
        var (warn, critical) = DomainQueries.Days(settings.Items);
        var now = clock.GetUtcNow();
        var list = new List<AppRoute>();
        foreach (var held in routes.Items.Take(MaxRoutes))
            if (held.State(g, blocked, now, warn, critical) is { } state) list.Add(new AppRoute(held.Row.Host, held.Row.Route.Protected, state.State, state.Reason, held.Row.UpdatedAt, held.Row.Route.HomeOnly, g.IsInstaller ? $"{held.Row.Route.UpstreamHost}:{held.Row.Route.UpstreamPort}" : null));
        var hosts = routes.Items.Select(x => x.Row.Host).ToHashSet();
        foreach (var x in refused.Items) if (!hosts.Contains(x.Host)) list.Add(new AppRoute(x.Host, false, AppStates.Refused, x.Reason, x.At));
        return new AppDetail(g, list, routes.Items.Count > MaxRoutes, audit.Items, blocked, (int)Math.Min(wrong.Items.Single(), int.MaxValue), (int)Math.Min(today.Items.Single().New, int.MaxValue), (int)Math.Min(today.Items.Single().Changes, int.MaxValue));
    }
}

/// <summary>What the form of an app needs: the grant to change (none for a new one) and the domains to choose from (at most two hundred are offered).</summary>
[NoTool("the apps' access area (keys and rights) is kept from the AI")]
public sealed class ReadAppForm : Service<AppFormQuery, AppForm>
{
    public const int MaxDomains = 200;

    public override ServiceInfo Info => new(Op.Read, "apps.manage", Area.Admin);

    protected override async ValueTask<Result<AppForm>> Run(Call<AppFormQuery> c)
    {
        var batch = c.Sql.Batch();
        var grant = batch.Add(AppRows.One, AppRows.Grant, c.In.Id ?? Guid.Empty);
        var granted = batch.Add(AppRows.OneDomains, AppRows.Domain, c.In.Id ?? Guid.Empty);
        var domains = batch.Add($"select id, name, cert_plan from domains order by name limit {MaxDomains + 1}", r => new AppDomainChoice(r.GetGuid(0), r.GetString(1), r.GetString(2)));
        await batch.RunAsync(c.Ct);
        if (c.In.Id is not null && grant.Items.Count == 0) return Error.NotFound();
        var g = grant.Items.Count == 0 ? null : AppRows.WithDomains(grant.Items[0].Grant, granted.Items.ToLookup(x => x.Grant, x => x.Domain));
        return new AppForm(g, [.. domains.Items.Take(MaxDomains)], domains.Items.Count > MaxDomains);
    }
}

/// <summary>The domains that are on, by name, for the choice of the domain a proposal is made on (the card "Addresses for new apps" of the proxy's settings); at most two hundred are offered.</summary>
[NoTool("a choice for the settings page")]
public sealed class ReadAddressDomains : Service<None, IReadOnlyList<string>>
{
    public const int Max = 200;
    public override ServiceInfo Info => new(Op.Read, Base.Accounts.BasePermissions.Settings, Area.Admin);
    protected override async ValueTask<Result<IReadOnlyList<string>>> Run(Call<None> c) =>
        await c.Sql.QueryAsync($"select name from domains where enabled order by name limit {Max}", r => r.GetString(0), c.Ct);
}

/// <summary>The one time the whole key is shown.</summary>
[NoTool("never a tool: it gives or widens what an app may do, or makes its key (the owner's rule of 2026-12-22); a tool may only take rights away: delete_grant, disable_grant")]
public sealed class CreateGrant(AppStore store, ProxyStore proxy) : Service<GrantRequest, GrantMade>
{
    public override ServiceInfo Info => new(Op.Execute, "apps.manage", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<GrantMade>> Run(Call<GrantRequest> c)
    {
        var (input, error) = GrantChecks.Check(c.In, await proxy.DomainsAsync(c.Ct), true);
        if (error is not null) return error;
        var made = await store.CreateAsync(input!, c.Ct);
        return made.Ok ? new GrantMade(made.Value.Grant, made.Value.Key) : made.Error!;
    }
}

[NoTool("never a tool: it gives or widens what an app may do, or makes its key (the owner's rule of 2026-12-22); a tool may only take rights away: delete_grant, disable_grant")]
public sealed class UpdateGrant(AppStore store, ProxyStore proxy) : Service<GrantRequest, GrantView>
{
    public override ServiceInfo Info => new(Op.Execute, "apps.manage", Area.Admin) { Danger = Danger.Dangerous };
    protected override Error? Validate(GrantRequest input) => input.Id is null ? Error.Invalid("invalid", "The id is missing.") : null;
    protected override async ValueTask<Result<GrantView>> Run(Call<GrantRequest> c)
    {
        var (input, error) = GrantChecks.Check(c.In, await proxy.DomainsAsync(c.Ct), false);
        if (error is not null) return error;
        var result = await store.UpdateAsync(c.In.Id!.Value, input!, c.Ct);
        if (!result.Ok) return result.Error!;
        return result.Value is { } g ? g : Error.NotFound();
    }
}

[NoTool("never a tool: it can also switch an app on, which gives rights back; disable_grant does the switching off")]
public sealed class SetGrantEnabled(AppStore store, AppApplier applier) : Service<EnabledIn, GrantView>
{
    public override ServiceInfo Info => new(Op.Execute, "apps.manage", Area.Admin) { Danger = Danger.Dangerous };
    protected override Error? Validate(EnabledIn input) => input.Enabled is null ? new Validator().Also(v => v.Fail("enabled", Validator.Required)).Error : null;
    protected override async ValueTask<Result<GrantView>> Run(Call<EnabledIn> c) => await GrantSwitch.RunAsync(store, applier, c, c.In.Id, c.In.Enabled!.Value);
}

/// <summary>The one switch of a grant, for the page's <see cref="SetGrantEnabled"/> (on or off) and the tool's <see cref="DisableGrant"/> (off only).</summary>
internal static class GrantSwitch
{
    public static async ValueTask<Result<GrantView>> RunAsync<TIn>(AppStore store, AppApplier applier, Call<TIn> c, Guid id, bool on)
    {
        if (!await store.SetEnabledAsync(id, on, c.Ct)) return Error.NotFound();
        applier.Poke(urgent: !on);   // switched off: the routes leave the proxy at once, not at the owner's next apply
        c.Wrote();                   // switching it off switched its routes off in the tables: the live view of the proxy looks again
        return await store.FindAsync(id, c.Ct) is { } g ? g : Error.NotFound();
    }
}

/// <summary>
/// Switches an app's access off and nothing else: its routes leave the proxy at once. The tool the AI has for taking an app's rights away; it can never switch one on (that gives rights back, <see cref="SetGrantEnabled"/> stays the person's).
/// Dangerous: the routes leave the running proxy without an apply.
/// </summary>
[Tool]
public sealed class DisableGrant(AppStore store, AppApplier applier) : Service<ById, GrantView>
{
    public override ServiceInfo Info => new(Op.Execute, "apps.manage", Area.Admin) { Danger = Danger.Dangerous, GoesOut = true };
    protected override async ValueTask<Result<GrantView>> Run(Call<ById> c) => await GrantSwitch.RunAsync(store, applier, c, c.In.Id, false);
}

/// <summary>{"overlap": false} for a key that was stolen: the old one stops at once instead of after ten minutes.</summary>
[NoTool("never a tool: it makes a new key for an app (the owner's rule of 2026-12-22)")]
public sealed class RotateGrantKey(AppStore store) : Service<RotateIn, KeyRotated>
{
    public override ServiceInfo Info => new(Op.Execute, "apps.manage", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<KeyRotated>> Run(Call<RotateIn> c) =>
        await store.RotateKeyAsync(c.In.Id, c.In.Overlap ?? true, c.Ct) is { } key ? new KeyRotated(key, (c.In.Overlap ?? true) ? (int)AppStore.KeyOverlap.TotalMinutes : 0) : Error.NotFound();
}

[Tool]
public sealed class DeleteGrant(AppStore store) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, "apps.manage", Area.Admin) { Danger = Danger.Dangerous, GoesOut = false };
    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var result = await store.DeleteAsync(c.In.Id, c.Ct);
        if (!result.Ok) return result.Error!;
        return result.Value ? default(None) : Error.NotFound();
    }
}

/// <summary>"Rückgängig" after an app was deleted: it comes back with its key (30 days).</summary>
[NoTool("never a tool: it gives an app its rights and key back (the owner's rule of 2026-12-22); the person restores it in the page")]
public sealed class RestoreGrant(AppStore store) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Execute, "apps.manage", Area.Admin);
    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var result = await store.RestoreAsync(c.In.Id, c.Ct);
        if (!result.Ok) return result.Error!;
        return result.Value ? default(None) : Error.NotFound();
    }
}

internal static class ValidatorExtensions
{
    public static Validator Also(this Validator v, Action<Validator> act) { act(v); return v; }
}
