using Base.Core;

namespace Caddy.Dns;

/// <summary>The errors every provider client answers with: a stable code and a fixed sentence. The provider's own text, and every secret, stay out of them.</summary>
internal static class DnsErrors
{
    public static Error Fail(string code) => new(ErrorKind.Failed, code, code switch
    {
        "dns.login_failed" => "The provider did not accept the login.", "dns.zone_not_found" => "The domain is not in this account.", "dns.rate_limited" => "The provider asks to slow down.",
        "dns.endpoint_insecure" => "The provider's address must be https.", "dns.unreachable" => "The provider cannot be reached.", "dns.unknown_kind" => "This kind of provider is not known.",
        _ => "The provider answered with an error.",
    });
}
