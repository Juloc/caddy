using System.Text.Json.Nodes;
using Base.Core;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy;

/// <summary>
/// What a route is made of and checked against before it is stored (moved from the 0.x endpoints; the rules are the ones of <see cref="ProxyValidator"/>). Pure: the domain and, for a custom route, what Caddy's adapter made of its text
/// are given in, so nothing here reads the database or calls the proxy's side.
/// </summary>
internal static class RouteInput
{
    /// <summary>The route the request describes, or every wrong field at once (FORM-02). <paramref name="adapted"/> is what the adapter made of a custom text; without it a custom route is refused (<c>custom.not_checked</c>).</summary>
    public static (RouteData?, Error?) Build(Guid id, RouteRequest b, DomainData? domain, JsonNode? adapted, bool homeOnly = false)
    {
        var v = new Validator();
        var kind = v.OneOf("kind", b.Kind, RouteKinds.All);
        var route = new RouteData(id, b.DomainId ?? Guid.Empty, (b.Label ?? "").Trim().ToLowerInvariant(), string.IsNullOrWhiteSpace(b.PathPrefix) ? "/" : b.PathPrefix.Trim(), kind,
            b.Position ?? 0, b.Enabled ?? true, b.CertSource ?? "inherit",
            kind == RouteKinds.Proxy ? b.UpstreamHost?.Trim().ToLowerInvariant() : null, kind == RouteKinds.Proxy ? b.UpstreamPort : null,
            kind == RouteKinds.Proxy && (b.UpstreamTls ?? false), kind == RouteKinds.Proxy && (b.UpstreamTlsSkipVerify ?? false), kind == RouteKinds.Proxy && (b.PreserveHost ?? false),
            kind == RouteKinds.Redirect ? b.RedirectTarget?.Trim() : null, kind == RouteKinds.Redirect && (b.RedirectPermanent ?? false),
            kind == RouteKinds.Custom ? b.CustomText : null, kind == RouteKinds.Custom ? adapted : null,
            kind == RouteKinds.Answer ? b.AnswerStatus : null, kind == RouteKinds.Answer ? b.AnswerBody ?? "" : null,
            v.OptionalText("note", b.Note, 500), b.Protected ?? false, HomeOnly: homeOnly, AbroadPath: string.IsNullOrWhiteSpace(b.AbroadPath) ? null : b.AbroadPath.Trim(), World: b.World ?? false);
        ProxyValidator.CheckRoute(route, domain, v);
        return v.Error is { } e ? (null, e) : (route, null);
    }

    /// <summary>The statement that makes a route go: one an app made leaves a row in <c>app_removed</c> (reason removed_by_owner), so the app's next GET says so, unless the app itself had asked for the removal. The administrator's choice of an app's route (app_access_choices) goes with it, into the bin beside the row. One statement (DATA-01). $1 is the ids.</summary>
    public const string DeleteSql =
        """
        with d as (delete from routes where id = any($1) returning *),
             old as (delete from bin_items where deleted_at < now() - interval '30 days'),
             c as (delete from app_access_choices a using d join domains dm on dm.id = d.domain_id
                   where d.made_by is not null and a.path_prefix = d.path_prefix and a.host = case when d.label = '' then dm.name else d.label || '.' || dm.name end returning d.id, a.host, a.path_prefix, a.protected),
             b as (insert into bin_items (batch, kind, payload, extra)
                   select $2::uuid, 'route', to_jsonb(d), (select jsonb_build_object('host', c.host, 'path', c.path_prefix, 'protected', c.protected) from c where c.id = d.id) from d),
             r as (insert into app_removed (grant_id, host, reason, at)
                   select d.made_by, case when d.label = '' then dm.name else d.label || '.' || dm.name end, 'removed_by_owner', now()
                   from d join domains dm on dm.id = d.domain_id where d.made_by is not null and not d.removal_asked
                   on conflict (grant_id, host) do update set reason = excluded.reason, at = excluded.at)
        select count(*) from d
        """;

    public const string DomainColumns = "id, name, cert_plan, cover_apex, challenge, dns_provider_id, enabled, extra_wildcards";

    public static DomainData ReadDomain(Npgsql.NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6), r.GetFieldValue<string[]>(7));
}
