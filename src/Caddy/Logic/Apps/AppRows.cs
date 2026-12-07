using Caddy.Apps;
using Npgsql;

namespace Caddy;

/// <summary>
/// The statements behind the pages of the apps (the owner's side; the door the apps call and the applier use the store, unchanged). What waits for an apply is measured in the statement itself, against the routes of the live revision, by the rule
/// of <see cref="AppStates.Of"/>: a route of an app that asked for its removal waits, so does one that is on, whose app is on, and that the proxy does not run as it is saved (not live, off there, or another login rule).
/// </summary>
internal static class AppRows
{
    /// <summary>The routes of the live revision by id, with the two facts a state needs (the revision's data is read once for the statement).</summary>
    public const string Live = "live as materialized (select e.elem ->> 'id' as id, (e.elem ->> 'enabled')::boolean as en, (e.elem ->> 'protected')::boolean as pr, coalesce((e.elem ->> 'homeOnly')::boolean, false) as ho, e.elem ->> 'upstreamHost' as uh, (e.elem ->> 'upstreamPort')::int as up from proxy_state ps join revisions rv on rv.id = ps.live_revision_id and rv.kind <> 'adopt', jsonb_array_elements(rv.data -> 'routes') as e(elem) where ps.id = 1)";

    /// <summary>True for a route (<c>r</c>) of an app (<c>g</c>) that waits for an apply.</summary>
    public const string Waits = "(r.removal_asked or (g.enabled and r.enabled and not exists (select 1 from live l where l.id = r.id::text and l.en and l.pr = r.protected and l.ho = r.home_only and l.uh is not distinct from r.upstream_host and l.up is not distinct from r.upstream_port)))";

    public const int PerPage = 20;   // a row folds open to the rules of the app (no more statements): twenty rows and the shell stay far under the 100 kB of the budget

    private const string Columns = "g.id, g.name, g.label, g.upstream_host, g.upstream_port, g.upstream_tls, g.mode, g.patterns, g.any_name, g.max_routes, g.new_names_per_day, g.enabled, g.key_id, g.last_call_at, g.created_at, g.changes_per_day, g.kind";

    /// <summary>The page of grants: $1 and $2 the cursor (label, name), $3 the limit. The columns of <see cref="Grant"/>, then the routes the app holds, the routes that wait and whether anything of any app waits.</summary>
    public static readonly string Page = $"""
        with {Live}
        select {Columns},
               (select count(*) from routes r where r.made_by = g.id)::int,
               (select count(*) from routes r where r.made_by = g.id and {Waits})::int,
               exists (select 1 from routes r join app_grants g on g.id = r.made_by where {Waits}),
               (select live_revision_id from proxy_state where id = 1)
        from app_grants g
        where $1::text is null or (g.label, g.name) > ($1::text, $2::text)
        order by g.label, g.name
        limit $3
        """;

    /// <summary>The domains of the grants of that page, by the same keys.</summary>
    public const string PageDomains =
        """
        select gd.grant_id, d.id, d.name from app_grant_domains gd join domains d on d.id = gd.domain_id
        where gd.grant_id in (select g.id from app_grants g where $1::text is null or (g.label, g.name) > ($1::text, $2::text) order by g.label, g.name limit $3)
        order by d.name
        """;

    /// <summary>One grant with the same counts as the page ($1 the id).</summary>
    public static readonly string One = $"""
        with {Live}
        select {Columns},
               (select count(*) from routes r where r.made_by = g.id)::int,
               (select count(*) from routes r where r.made_by = g.id and {Waits})::int,
               false,
               (select live_revision_id from proxy_state where id = 1)
        from app_grants g where g.id = $1
        """;

    public const string OneDomains = "select gd.grant_id, d.id, d.name from app_grant_domains gd join domains d on d.id = gd.domain_id where gd.grant_id = $1 order by d.name";

    public sealed record GrantRowRead(GrantView Grant, bool AnyWaiting, Guid? LiveRevision);

    /// <summary>A row of <see cref="Page"/> or <see cref="One"/>; its domains are put in by <see cref="WithDomains"/>.</summary>
    public static GrantRowRead Grant(NpgsqlDataReader r) => new(new GrantView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.GetBoolean(5), r.GetString(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.GetInt32(9), r.GetInt32(10),
        r.GetBoolean(11), r.GetString(12), [], r.GetInt32(17), r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13), r.GetFieldValue<DateTimeOffset>(14), r.GetInt32(18), r.GetInt32(15), r.GetString(16)), r.GetBoolean(19), r.IsDBNull(20) ? null : r.GetGuid(20));

    public static (Guid Grant, GrantDomain Domain) Domain(NpgsqlDataReader r) => (r.GetGuid(0), new GrantDomain(r.GetGuid(1), r.GetString(2)));

    public static GrantView WithDomains(GrantView g, ILookup<Guid, GrantDomain> domains) => g with { Domains = [.. domains[g.Id]] };
}
