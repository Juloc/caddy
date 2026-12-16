using Base.Core;

namespace Caddy.Proxy;

/// <summary>
/// Starts the apply a page asked for and waits for it only as long as a request should wait. The apply itself is <see cref="ApplyEngine"/> and its steps never follow the request (the engine has its own limit of time and its own steps, rollback
/// included), so here it runs on its own too: a page that waited for the end, or lost its connection, would otherwise end the wait and not the apply. When the apply is done within <see cref="Wait"/> the answer carries its end; when it is not the
/// answer carries the revision that is being applied, and the page of that revision says how far it is (a plain "refresh" link: it needs no script and no live channel).
/// </summary>
public sealed class ApplyRunner(ApplyEngine engine, RevisionStore revisions, ProxyStore store, CertificateService certificates, ProxyLive live, ILogger<ApplyRunner> log) : Caddy.Apps.ISetupApply
{
    /// <summary>How long a request waits for the end of an apply. Replaced in tests.</summary>
    public TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(15);

    public async Task<Result<ApplyStarted>> StartAsync(Guid? actorId, string actorName, StartApplyIn input, CancellationToken ct)
    {
        ApplyRequest request;
        if (input.Back is { } back)
        {
            var data = await ApplyLogic.BackToData(back, revisions, store, ct);
            if (!data.Ok) return data.Error!;
            var snapshot = data.Value;
            request = new ApplyRequest(actorId, actorName, "", input.Expect, input.AcceptDrift, false, snapshot, "back_to", back,
                AfterSealed: AfterApply.Restored(revisions, snapshot, certificates));
        }
        else request = new ApplyRequest(actorId, actorName, "", input.Expect, input.AcceptDrift, AfterSealed: AfterApply.Certificates(certificates));

        return await RunAsync(request, Wait, ct);
    }

    /// <summary>How long a tool waits: the engine's watch of the locked hosts takes up to a minute after the load. Replaced in tests.</summary>
    public TimeSpan ToolWait { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>
    /// The apply of a tool (ROUTE-TOOLS.md): the saved state (<paramref name="expect"/> is the digest of the preview) or the state before the live one (<paramref name="back"/>), with the guard of the locked hosts and the watch,
    /// and never a change of the secret files. The watch and its rollback run in the engine, so they happen also when the tool's caller has gone.
    /// </summary>
    public async Task<Result<ApplyStarted>> StartToolAsync(Guid? actorId, string actorName, string reason, string? expect, Guid? back, CancellationToken ct)
    {
        ApplyRequest request;
        if (back is { } id)
        {
            var data = await ApplyLogic.BackToData(id, revisions, store, ct);
            if (!data.Ok) return data.Error!;
            var snapshot = data.Value;
            request = new ApplyRequest(actorId, actorName, reason, null, false, false, snapshot, "back_to", id, KeepSecretFiles: true, GuardLocked: true, Watch: true,
                AfterSealed: AfterApply.Restored(revisions, snapshot, certificates));
        }
        else request = new ApplyRequest(actorId, actorName, reason, expect, false, AfterSealed: AfterApply.Certificates(certificates), KeepSecretFiles: true, GuardLocked: true, Watch: true);
        return await RunAsync(request, ToolWait, ct);
    }

    /// <summary>
    /// The apply of the first setup (ARCHITECTURE.md, section 16): today's tables as they are, started on its own like every apply; the caller awaits the end for as long as it likes (the setup door answers at once and a background task waits).
    /// </summary>
    public Task<Result<ApplyOutcome>> ApplyForSetupAsync()
    {
        var code = RevisionReason.Code(RevisionReason.Setup);
        return Launch(new ApplyRequest(null, code, code, AfterSealed: AfterApply.Certificates(certificates)));
    }

    private Task<Result<ApplyOutcome>> Launch(ApplyRequest request) =>
        // on its own: not tied to the request that asked (a closed tab must not leave a load without its check and its rollback)
        Task.Run<Result<ApplyOutcome>>(async () =>
        {
            try { return await engine.ApplyAsync(request, CancellationToken.None); }
            catch (Exception e)
            {
                log.LogError(e, "An apply ended with an exception");
                return new Error(ErrorKind.Failed, "apply.failed", "The apply could not be finished.");
            }
            finally { live.Touch(); }
        }, CancellationToken.None);

    private async Task<Result<ApplyStarted>> RunAsync(ApplyRequest request, TimeSpan wait, CancellationToken ct)
    {
        var run = Launch(request);

        if (await Task.WhenAny(run, Task.Delay(wait, ct)) == run) return Answer(await run);
        // it still runs: the revision it made (the engine records it before it loads anything), which is what the page of the apply shows
        for (var i = 0; i < 20 && !run.IsCompleted; i++)
        {
            if (await revisions.ApplyingIdAsync(ct) is { } id) return new ApplyStarted(id, null);
            await Task.Delay(100, ct);
        }
        // no revision yet and no end: the apply is slow before it records anything (the proxy does not answer); the history will show what became of it
        return new Error(ErrorKind.Conflict, "apply.running", "The apply is still running.");
    }

    private static Result<ApplyStarted> Answer(Result<ApplyOutcome> outcome) =>
        outcome.Ok ? new ApplyStarted(outcome.Value.RevisionId, outcome.Value) : outcome.Error!;
}
