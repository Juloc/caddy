using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Caddy.Dns;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Services;

// The DNS providers: the first area of the pilot written the way 1.0 wants it. A read is a read service on the request's one read connection, a change a write service in a transaction of its own, the statements are the ones of the 0.x store
// (ProxyStore keeps its copies for the background services and the apply until the domains and routes follow); a call to the provider is Execute because it must not hold a connection while it waits.

public sealed record ProviderDomain(Guid Id, string Name, bool Enabled);

/// <summary>
/// A provider as the page shows it: the account, the last calls (for the row that folds open), the last read and the last write (the two states of the row) and the domains that use it.
/// </summary>
public sealed record ProviderRow(ProviderView Provider, IReadOnlyList<ProviderCallView> Calls, ProviderCallView? LastRead, ProviderCallView? LastWrite, IReadOnlyList<ProviderDomain> Domains);

public sealed record ProviderList(Page<ProviderRow> Providers);

internal static class ProviderErrors
{
    /// <summary>The kind of an account is what its secret and its calls are made for: another kind is another account (delete it and make a new one).</summary>
    public static readonly Error KindFixed = Error.Invalid("provider.kind_fixed", "The kind of a provider cannot be changed.");
}

/// <summary>The four statements behind the rows of the providers page: they travel in ONE trip, and none of them is per row.</summary>
internal static class ProviderRows
{
    public const int CallsShown = 5;
    public const string Columns = "id, kind, label, customer_number, endpoint, created_at, length(secret_box) > 0";

    // the providers of the answer: a page by label, or one by id (the parameters of the statements below follow the choice)
    private const string ListIds = "select id from dns_providers where $1::text is null or label > $1 order by label limit $2";
    private const string OneId = "select id from dns_providers where id = $1";

    public static ProviderView View(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5), r.GetBoolean(6));

    public static async ValueTask<List<ProviderRow>> LoadAsync(SqlScope sql, bool one, object?[] args, CancellationToken ct)
    {
        var ids = one ? OneId : ListIds;
        var batch = sql.Batch();
        var providers = batch.Add($"select {Columns} from dns_providers where id in ({ids}) order by label", View, args);
        var calls = batch.Add($"""
            select provider_id, at, what, domain_name, ok, error_code, duration_ms from (
              select c.*, row_number() over (partition by c.provider_id order by c.id desc) as n
              from dns_provider_calls c where c.provider_id in ({ids})) x
            where n <= {CallsShown} order by provider_id, n
            """, Call, args);
        // the last read and the last write of each account, whatever lies between (a login that failed counts as a read)
        var states = batch.Add($"""
            select distinct on (provider_id, k) provider_id, k, at, what, domain_name, ok, error_code, duration_ms from (
              select c.*, case when what like '%.write' then 'write' else 'read' end as k
              from dns_provider_calls c where c.provider_id in ({ids})) x
            order by provider_id, k, id desc
            """, r => (Provider: r.GetGuid(0), Kind: r.GetString(1), Call: new ProviderCallView(r.Time(2), r.GetString(3), r.TextOrNull(4), r.GetBoolean(5), r.TextOrNull(6), r.GetInt32(7))), args);
        var domains = batch.Add($"select dns_provider_id, id, name, enabled from domains where dns_provider_id in ({ids}) order by name",
            r => (Provider: r.GetGuid(0), Domain: new ProviderDomain(r.GetGuid(1), r.GetString(2), r.GetBoolean(3))), args);
        await batch.RunAsync(ct);
        var callsBy = calls.Items.ToLookup(x => x.Provider, x => x.Call);
        var domainsBy = domains.Items.ToLookup(x => x.Provider, x => x.Domain);
        return [.. providers.Items.Select(p => new ProviderRow(p, [.. callsBy[p.Id]],
            states.Items.FirstOrDefault(x => x.Provider == p.Id && x.Kind == "read").Call, states.Items.FirstOrDefault(x => x.Provider == p.Id && x.Kind == "write").Call, [.. domainsBy[p.Id]]))];
    }

    private static (Guid Provider, ProviderCallView Call) Call(NpgsqlDataReader r) =>
        (r.GetGuid(0), new ProviderCallView(r.Time(1), r.GetString(2), r.TextOrNull(3), r.GetBoolean(4), r.TextOrNull(5), r.GetInt32(6)));
}

/// <summary>
/// The providers page's one read: a page of providers by label with their calls, states and domains, all in ONE trip (no call per row; 0.x asked the calls of every provider one by one). Nothing secret is read: only whether keys exist.
/// </summary>
[NoTool("shows DNS provider accounts, which sit next to the secret keys; kept from the AI")]
public sealed class ReadProviderList : Service<PageIn, ProviderList>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<ProviderList>> Run(Call<PageIn> c)
    {
        var page = c.In.Request;
        var after = Cursor.TryDecode(page.Cursor, 1, out var parts) ? parts[0] : null;
        var rows = await ProviderRows.LoadAsync(c.Sql, false, [after, page.Limit + 1], c.Ct);
        var list = Page<ProviderRow>.From(rows, page.Limit, p => Cursor.Encode(p.Provider.Label));
        return new ProviderList(list);
    }
}

/// <summary>The plain list of providers (what the forms of domains choose from): any signed-in person with the permission, no calls.</summary>
[NoTool("a list of DNS provider accounts for a form; the provider area is kept from the AI")]
public sealed class ReadProviders : Service<PageIn, Page<ProviderView>>
{
    public override ServiceInfo Info => new(Op.Read, "proxy.read");

    protected override async ValueTask<Result<Page<ProviderView>>> Run(Call<PageIn> c)
    {
        var page = c.In.Request;
        var after = Cursor.TryDecode(page.Cursor, 1, out var parts) ? parts[0] : null;
        var rows = await c.Sql.QueryAsync($"select {ProviderRows.Columns} from dns_providers where $1::text is null or label > $1 order by label limit $2",
            ProviderRows.View, c.Ct, after, page.Limit + 1);
        return Page<ProviderView>.From(rows, page.Limit, p => Cursor.Encode(p.Label));
    }
}

/// <summary>One provider with its calls, states and domains (the page of its test and its edit).</summary>
[NoTool("shows a DNS provider account, which sits next to the secret keys; kept from the AI")]
public sealed class ReadProvider : Service<ById, ProviderRow>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<ProviderRow>> Run(Call<ById> c)
    {
        var rows = await ProviderRows.LoadAsync(c.Sql, true, [c.In.Id], c.Ct);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

public sealed record ProviderCalls(IReadOnlyList<ProviderCallView> Items);

/// <summary>The last calls to one provider account, newest first (no secret in them).</summary>
[NoTool("shows the calls made with a DNS provider's keys; kept from the AI")]
public sealed class ReadProviderCalls : Service<CallsQuery, ProviderCalls>
{
    public override ServiceInfo Info => new(Op.Read, "dns.read", Area.Admin);

    protected override async ValueTask<Result<ProviderCalls>> Run(Call<CallsQuery> c)
    {
        var batch = c.Sql.Batch();
        var exists = batch.Add("select 1 from dns_providers where id = $1", r => r.GetInt32(0), c.In.Id);
        var calls = batch.Add("select at, what, domain_name, ok, error_code, duration_ms from dns_provider_calls where provider_id = $1 order by id desc limit $2",
            r => new ProviderCallView(r.Time(0), r.GetString(1), r.TextOrNull(2), r.GetBoolean(3), r.TextOrNull(4), r.GetInt32(5)), c.In.Id, Math.Clamp(c.In.Limit ?? 50, 1, ProviderCallLog.MaxPerAccount));
        await batch.RunAsync(c.Ct);
        if (exists.Items.Count == 0) return Error.NotFound();
        return new ProviderCalls(calls.Items);
    }
}

/// <summary>
/// A new provider. The keys reach the DNS of the domains, so the person confirms who they are first (AUTH-15, purpose <c>dns.provider</c>). The keys are sealed with the secret box under the provider's own id and never come back.
/// </summary>
[NoTool("hands over secret keys (has a step-up)")]
public sealed class CreateProvider(SecretBox box) : Service<NewProvider, ProviderView>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { StepUp = ProxyInput.StepUpPurpose };

    protected override Error? Validate(NewProvider input)
    {
        var (kind, _, _, _, v) = ProviderInput.Fields(input.Kind, input.Label, input.CustomerNumber, input.Endpoint);
        ProviderInput.Secret(v, kind, input.ApiKey, input.ApiPassword, required: true);
        return v.Error;
    }

    protected override async ValueTask<Result<ProviderView>> Run(Call<NewProvider> c)
    {
        var (kind, label, customer, endpoint, _) = ProviderInput.Fields(c.In.Kind, c.In.Label, c.In.CustomerNumber, c.In.Endpoint);
        var id = Ids.New();
        try
        {
            var rows = await c.Tx.QueryAsync("insert into dns_providers (id, kind, label, customer_number, endpoint, secret_box) values ($1, $6, $2, $3, $4, $5) returning id, kind, label, customer_number, endpoint, created_at, length(secret_box) > 0",
                r => new ProviderView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5), r.GetBoolean(6)), c.Ct,
                id, label, customer, endpoint, box.Encrypt(ProviderInput.SecretJson(c.In.ApiKey!.Trim(), (c.In.ApiPassword ?? "").Trim()), id), kind);
            return rows[0];
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("provider.label_taken", "A provider with this label exists."); }
    }
}

/// <summary>
/// Changes the visible fields of a provider; no keys, so no confirmation. Another address or customer number needs new keys (otherwise a test would send the old secret to the new place): then this refuses and
/// <see cref="ReplaceProviderKeys"/> is the way (0.x asked for the confirmation only when keys were sent: here the two cases are two services, because a step-up belongs to a service, not to its input).
/// </summary>
[NoTool("changes the proxy's setup or its data; a person decides")]
public sealed class UpdateProvider : Service<ProviderChange, ProviderView>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin);

    protected override Error? Validate(ProviderChange input) => ProviderInput.Fields(input.Kind, input.Label, input.CustomerNumber, input.Endpoint).Check.Error;

    protected override async ValueTask<Result<ProviderView>> Run(Call<ProviderChange> c)
    {
        var (kind, label, customer, endpoint, _) = ProviderInput.Fields(c.In.Kind, c.In.Label, c.In.CustomerNumber, c.In.Endpoint);
        var held = await c.Tx.QueryAsync("select customer_number, endpoint, kind from dns_providers where id = $1", r => (Customer: r.GetString(0), Endpoint: r.GetString(1), Kind: r.GetString(2)), c.Ct, c.In.Id);
        if (held.Count == 0) return Error.NotFound();
        if (held[0].Kind != kind) return ProviderErrors.KindFixed;
        if (held[0].Endpoint != endpoint || held[0].Customer != customer)
        {
            var v = new Validator(); v.Fail("apiKey", "provider.secret_again"); v.Fail("apiPassword", "provider.secret_again");
            return v.Error!;
        }
        try
        {
            var rows = await c.Tx.QueryAsync("update dns_providers set label = $2 where id = $1 returning id, kind, label, customer_number, endpoint, created_at, length(secret_box) > 0",
                r => new ProviderView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5), r.GetBoolean(6)), c.Ct, c.In.Id, label);
            return rows.Count == 1 ? rows[0] : Error.NotFound();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("provider.label_taken", "A provider with this label exists."); }
    }
}

/// <summary>New keys for a provider (and, with them, a new address or customer number): the step that reaches the DNS of the domains, so it asks for the confirmation (AUTH-15, purpose <c>dns.provider</c>).</summary>
[NoTool("hands over secret keys (has a step-up)")]
public sealed class ReplaceProviderKeys(SecretBox box) : Service<ProviderKeysChange, ProviderView>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { StepUp = ProxyInput.StepUpPurpose };

    protected override Error? Validate(ProviderKeysChange input)
    {
        var (kind, _, _, _, v) = ProviderInput.Fields(input.Kind, input.Label, input.CustomerNumber, input.Endpoint);
        ProviderInput.Secret(v, kind, input.ApiKey, input.ApiPassword, required: true);
        return v.Error;
    }

    protected override async ValueTask<Result<ProviderView>> Run(Call<ProviderKeysChange> c)
    {
        var (kind, label, customer, endpoint, _) = ProviderInput.Fields(c.In.Kind, c.In.Label, c.In.CustomerNumber, c.In.Endpoint);
        if (await c.Tx.QueryAsync("select kind from dns_providers where id = $1", r => r.GetString(0), c.Ct, c.In.Id) is not [var held]) return Error.NotFound();
        if (held != kind) return ProviderErrors.KindFixed;
        try
        {
            var rows = await c.Tx.QueryAsync("update dns_providers set label = $2, customer_number = $3, endpoint = $4, secret_box = $5 where id = $1 returning id, kind, label, customer_number, endpoint, created_at, length(secret_box) > 0",
                r => new ProviderView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.Time(5), r.GetBoolean(6)), c.Ct,
                c.In.Id, label, customer, endpoint, box.Encrypt(ProviderInput.SecretJson(c.In.ApiKey!.Trim(), (c.In.ApiPassword ?? "").Trim()), c.In.Id));
            return rows.Count == 1 ? rows[0] : Error.NotFound();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("provider.label_taken", "A provider with this label exists."); }
    }
}

[NoTool("deletes; a person decides")]
public sealed class DeleteProvider : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, "dns.write", Area.Admin) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        try { return await c.Tx.ExecAsync("delete from dns_providers where id = $1", c.Ct, c.In.Id) == 1 ? default(None) : Error.NotFound(); }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation) { return Error.Conflict("provider.in_use", "A domain uses this provider."); }
    }
}

/// <summary>Proves that the login works and that every domain that uses the provider is a zone of this account (a login at the provider, outside).</summary>
[NoTool("calls the DNS provider with its keys")]
public sealed class TestProvider(ProviderChecks checks) : Service<ById, ProviderTestResult>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin);
    protected override async ValueTask<Result<ProviderTestResult>> Run(Call<ById> c) => await checks.TestAsync(c.In.Id, c.Ct) is { } result ? result : Error.NotFound();
}

/// <summary>Writes one TXT record and removes it again: asked for explicitly (the page confirms first), never by itself; the server asks too, not only the page.</summary>
[NoTool("writes a test record at the DNS provider with its keys")]
public sealed class TestProviderWrite(ProviderChecks checks) : Service<WriteTestBody, WriteTestResult>
{
    public override ServiceInfo Info => new(Op.Execute, "dns.write", Area.Admin);

    protected override Error? Validate(WriteTestBody input) =>
        input.DomainId is null ? Error.Invalid("dns.no_provider", "Choose a domain.") : input.Confirm != true ? Error.Invalid("dns.confirm_required", "Confirm that one record is written and removed.") : null;

    protected override async ValueTask<Result<WriteTestResult>> Run(Call<WriteTestBody> c) => await checks.TestWriteAsync(c.In.ProviderId, c.In.DomainId!.Value, c.UserId, c.Caller.Name, c.Ct);
}
