using Base.Core;
using Base.Service;

namespace Base.PartsFixtureA;

/// <summary>A service of the first part: it answers a word. Not a tool.</summary>
[NoTool("a fixture of the tests")]
public sealed class PartPing : Service<None, string>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override ValueTask<Result<string>> Run(Call<None> c) => ValueTask.FromResult<Result<string>>("pong");
}
