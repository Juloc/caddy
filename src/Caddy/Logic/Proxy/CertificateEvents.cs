namespace Caddy.Proxy;

/// <summary>What the proxy did the last time it tried to get a certificate for a name (read from the proxy's log): when, whether it worked, and the reason when it did not.</summary>
public sealed record CertificateAttempt(DateTimeOffset At, bool Succeeded, string? Detail);

/// <summary>
/// The source of the column "Letzter Versuch" of the certificates page. Another part fills it from the proxy's log; until then <see cref="NoCertificateEvents"/> answers nothing and the page shows no such column.
/// Keys are the certificate subjects (<c>app.example.com</c>, <c>*.example.com</c>).
/// </summary>
public interface ICertificateEvents
{
    Task<IReadOnlyDictionary<string, CertificateAttempt>> LastAttemptsAsync(IReadOnlyCollection<string> subjects, CancellationToken ct);
}

/// <summary>The empty default: no attempt is known.</summary>
public sealed class NoCertificateEvents : ICertificateEvents
{
    public Task<IReadOnlyDictionary<string, CertificateAttempt>> LastAttemptsAsync(IReadOnlyCollection<string> subjects, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, CertificateAttempt>>(new Dictionary<string, CertificateAttempt>());
}
