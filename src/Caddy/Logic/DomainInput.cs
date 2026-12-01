using Base.Core;
using Caddy.Proxy;

namespace Caddy;

/// <summary>
/// What the services of the domains check before anything is written (moved as it was from the 0.x endpoints; the rules are those of <see cref="ProxyValidator"/>). Pure: the provider the domain names is handed in by the service, which read it
/// in its own transaction. A field that does not belong to the chosen plan or proof is cleared here, as the 0.x dialog did (a wildcard plan has the DNS proof, the DNS proof has a provider, only a wildcard has extra labels).
/// </summary>
internal static class DomainInput
{
    public static (DomainData?, Error?) Check(Guid id, DomainRequest body, IReadOnlyList<ProviderData> providers)
    {
        var v = new Validator();
        var name = v.Text("name", body.Name, ProxyValidator.MaxHost).ToLowerInvariant();
        var plan = v.OneOf("certPlan", body.CertPlan, ["single", "wildcard"]);
        var challenge = body.Challenge is null && plan == "single" ? "http" : v.OneOf("challenge", body.Challenge, ["http", "dns"]);
        var domain = new DomainData(id, name, plan, body.CoverApex ?? true, challenge, body.DnsProviderId, body.Enabled ?? true,
            [.. (body.ExtraWildcards ?? []).Select(x => (x ?? "").Trim().ToLowerInvariant())]);
        if (v.Ok) ProxyValidator.CheckDomain(domain, providers, v);
        return v.Error is { } e ? (null, e) : (domain, null);
    }

    /// <summary>The labels of the extra-wildcard field: separated by commas, spaces or semicolons, lower case, without empty parts (the check decides what is valid).</summary>
    public static string[] SplitLabels(string? text) => [.. (text ?? "").ToLowerInvariant().Split([',', ';', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)];
}
