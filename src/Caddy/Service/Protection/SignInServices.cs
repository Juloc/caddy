using Base.Core;
using Base.Service;
using Caddy.Protection;

namespace Caddy.Services;

// The tab "Unbekannte Anmeldungen" (ARCHITECTURE.md, "Own addresses and unknown sign-ins"): sign-ins from addresses that are not on the owner's fixed list, and the fixed list. All of it lists addresses, so the administrator only (SEC-03).

public sealed record SignInsData(IReadOnlyList<SignInView> Rows, IReadOnlyList<FixedView> Fixed);

/// <summary>The unknown sign-ins (the newest hundred that are not dismissed and not on the list) and the fixed list, in one trip over the request's connection.</summary>
[Tool]
public sealed class ReadSignIns : Service<None, SignInsData>
{
    public override ServiceInfo Info => new(Op.Read, "protection.read", Area.Admin);
    protected override async ValueTask<Result<SignInsData>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var rows = batch.Add(SignIns.ListSql, SignIns.ReadRow);
        var listed = batch.Add(SignIns.FixedSql, SignIns.ReadFixed);
        await batch.RunAsync(c.Ct);
        var keys = listed.Items.Select(f => f.Key).ToList();
        return new SignInsData([.. rows.Items.Select(r => SignIns.WithSuggestion(r, keys))], listed.Items);
    }
}

/// <summary>"Meins": the address of a row goes on the fixed list (never blocked, never limited); the row is dismissed with it.</summary>
[NoTool("changes who is blocked; a person decides")]
public sealed class MarkSignInOwn(BlockService blocks, SignIns signIns) : Service<SignInKeyIn, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<None>> Run(Call<SignInKeyIn> c)
    {
        if (await signIns.AddressOfAsync(c.In.Host ?? "", c.In.Key ?? "", c.Ct) is not { } address) return Error.NotFound();
        var r = await blocks.AddFixedAsync(address, "marked from the sign-ins", c.Ct);
        return r.Ok ? default(None) : r.Error!;
    }
}

/// <summary>"Sperren": a normal manual block of the row's address (a day), and the row is dismissed.</summary>
[NoTool("changes who is blocked; a person decides")]
public sealed class BlockSignIn(BlockService blocks) : Service<SignInKeyIn, None>
{
    public const int Minutes = 24 * 60;
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<None>> Run(Call<SignInKeyIn> c)
    {
        var r = await blocks.BlockSignInAsync(c.In.Host ?? "", c.In.Key ?? "", Minutes, c.UserId, c.Caller.Name, c.Ct);
        return r.Ok ? default(None) : r.Error!;
    }
}

[NoTool("changes who is blocked; a person decides")]
public sealed class AddFixedAddress(BlockService blocks) : Service<TrustedIn, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin) { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<None>> Run(Call<TrustedIn> c)
    {
        var r = await blocks.AddFixedAsync(c.In.Address, c.In.Note, c.Ct);
        return r.Ok ? default(None) : r.Error!;
    }
}

[NoTool("changes who is blocked; a person decides")]
public sealed class RemoveFixedAddress(BlockService blocks) : Service<AddressIn, None>
{
    public override ServiceInfo Info => new(Op.Execute, "protection.write", Area.Admin);
    protected override async ValueTask<Result<None>> Run(Call<AddressIn> c) => await blocks.RemoveFixedAsync(c.In.Address ?? "", c.Ct) ? default(None) : Error.NotFound();
}
