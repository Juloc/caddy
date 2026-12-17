using Base.Core;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy;

/// <summary>A route as the interface gets it: the route itself and, for one an app made, the shown name of that app.</summary>
public sealed record RouteWithApp(RouteData Route, string? MadeByLabel);

/// <summary>
/// What the services of the domains and routes check and build before the stores are asked (moved as it was from the 0.x endpoints; the rules are the ones of <see cref="ProxyValidator"/>). Pure rules and the checks that need the stores' answers; no statement of its own.
/// </summary>
internal static class ProxyInput
{
    /// <summary>What stands in the account's history when someone confirms before saving the keys of a DNS provider (AUTH-15).</summary>
    public const string StepUpPurpose = "dns.provider";

    /// <summary>Does the request try to change anything of an app's route besides "enabled"? A field that is not sent (or is empty) does not.</summary>
    public static bool ChangesMoreThanEnabled(RouteRequest b, RouteData held)
    {
        static bool Text(string? sent, string? have, bool lower = false) => !string.IsNullOrEmpty(sent) && (lower ? sent.Trim().ToLowerInvariant() : sent.Trim()) != (have ?? "");
        return b.DomainId is { } d && d != held.DomainId || Text(b.Label, held.Label, true) || Text(b.PathPrefix, held.PathPrefix) || Text(b.Kind, held.Kind) || b.Position is { } p && p != held.Position
            || Text(b.CertSource, held.CertSource) || Text(b.UpstreamHost, held.UpstreamHost, true) || b.UpstreamPort is { } port && port != held.UpstreamPort
            || b.UpstreamTls is { } tls && tls != held.UpstreamTls || b.UpstreamTlsSkipVerify is { } skip && skip != held.UpstreamTlsSkipVerify || b.PreserveHost is { } ph && ph != held.PreserveHost
            || Text(b.RedirectTarget, held.RedirectTarget) || b.RedirectPermanent is true && !held.RedirectPermanent || Text(b.CustomText, held.CustomText) || b.AnswerStatus is { } a && a != held.AnswerStatus
            || Text(b.AnswerBody, held.AnswerBody) || Text(b.Note, held.Note) || Text(b.AbroadPath, held.AbroadPath) || b.World is { } w && w != held.World || b.Protected is { } pr && pr != held.Protected;
    }

    public static string Endpoint(Validator v, string? value, bool internalIssuer)
    {
        var s = v.OptionalText("endpoint", value, 200);
        if (!ProxyValidator.IsProviderEndpoint(s)) v.Fail("endpoint", Validator.NotValid);
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !internalIssuer) v.Fail("endpoint", "provider.endpoint_insecure");   // credentials would travel in the clear
        return s;
    }
}
