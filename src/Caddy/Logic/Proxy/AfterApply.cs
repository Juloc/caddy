namespace Caddy.Proxy;

/// <summary>What follows a sealed apply (<see cref="ApplyRequest.AfterSealed"/>), written once.</summary>
public static class AfterApply
{
    /// <summary>The certificate watch looks at the new configuration.</summary>
    public static Func<CancellationToken, Task> Certificates(CertificateService certificates) => _ => { certificates.Trigger(); return Task.CompletedTask; };

    /// <summary>"Back to this one": the tables take the data of the older revision, then <see cref="Certificates"/>. A failure is thrown and the engine reports it as <c>apply.after_failed</c>.</summary>
    public static Func<CancellationToken, Task> Restored(RevisionStore revisions, Snapshot snapshot, CertificateService certificates) => async token =>
    {
        if (await revisions.RestoreDataAsync(snapshot, token) is { Ok: false } failed) throw new InvalidOperationException(failed.Error!.Code);
        certificates.Trigger();
    };
}
