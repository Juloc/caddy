namespace Caddy.Proxy;

/// <summary>What the proxy did the last time it tried to get a certificate for a name, as the certificates page shows it: when, whether it worked, and the reason when it did not (from <see cref="ICertificateEvents"/>, the proxy's own log).</summary>
public sealed record CertificateAttempt(DateTimeOffset At, bool Succeeded, string? Detail)
{
    public static CertificateAttempt From(CertificateEvent e) => new(e.At, e.Ok, e.Ok ? null : e.Message);
}
