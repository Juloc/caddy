using Base.Core;
using Base.Service;
using Base.Ui;

namespace StartApp.Items;

/// <summary>
/// The title of an entry of the person, live or in the bin, for the name in a toast ("Entry "Buy milk" deleted", decision 571). Only their own entry (DATA-03): another person's is 404. Not a tool: the toast is the person's own page.
/// </summary>
[NoTool("the name in a toast after the person's own step")]
public sealed class ReadItemTitle : Service<Guid, string>
{
    public override ServiceInfo Info => new(Op.Read, "items.read");

    protected override async ValueTask<Result<string>> Run(Call<Guid> c)
    {
        // no "deleted_at is null": the toast of a delete names the entry that has just gone into the bin
        var rows = await c.Sql.QueryAsync("select title from sk_items where id = $1 and user_id = $2", r => r.GetString(0), c.Ct, c.In, c.UserId);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

/// <summary>The app's answer to <see cref="IHintNames"/>: the title of an entry (kind <c>item</c>) through the read service, so a person who may not read it (or has no right to read at all) gets none.</summary>
public sealed class ItemHintNames(RequestScope scope, ReadItemTitle read) : IHintNames
{
    public async ValueTask<string?> NameOf(string kind, Guid id, Caller caller, CancellationToken ct)
    {
        if (kind != "item") return null;
        var result = await scope.Run(read, id, ct);
        return result.Ok ? result.Value : null;
    }
}
