namespace Caddy.Dns;

/// <summary>
/// The development setup: plain http to a DNS provider or an address service, and documentation ranges accepted as public addresses. It comes from the host
/// environment (<c>CADDY_DEVELOPMENT=1</c>, set only in <c>dev/test-caddy.yml</c>), never from a setting in the database: a setting somebody with the
/// administrator's role can change must not loosen what the app may contact (review of milestone 3, point 7).
/// </summary>
public static class DevSetup
{
    public static bool IsOn { get; set; } = Environment.GetEnvironmentVariable("CADDY_DEVELOPMENT") == "1";
}
