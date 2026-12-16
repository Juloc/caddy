using System.Text.RegularExpressions;
using Base.Core;
using Caddy.Dns;

namespace Caddy.Proxy;

/// <summary>
/// What the services of the DNS providers check, once, for the create, the change and the new keys (moved as it was from the 0.x endpoints; the rules are those of <see cref="ProxyValidator"/>), per kind: netcup has a customer number, an API
/// key and an API password; every other kind has one API token (in the key's place) and no customer number and no password.
/// </summary>
internal static partial class ProviderInput
{
    public const int MaxSecret = 200;

    /// <summary>A token is plain characters only: it becomes a header value, so no space, no line break, nothing that could add a header.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._~+/=-]{8,200}\z")] private static partial Regex TokenRx();

    public static (string Kind, string Label, string Customer, string Endpoint, Validator Check) Fields(string? kind, string? label, string? customerNumber, string? endpoint)
    {
        var v = new Validator();
        var k = DnsKinds.Normalize(kind); if (!DnsKinds.IsKnown(k)) { v.Fail("kind", Validator.NotValid); k = DnsKinds.Netcup; }
        var l = v.Text("label", label, 100);
        string customer;
        if (DnsKinds.IsToken(k)) { customer = (customerNumber ?? "").Trim(); if (customer.Length > 0) v.Fail("customerNumber", Validator.NotValid); }   // a token account has none
        else { customer = v.Text("customerNumber", customerNumber, 20); if (!ProxyValidator.IsCustomerNumber(customer)) v.Fail("customerNumber", Validator.NotValid); }
        return (k, l, customer, ProxyInput.Endpoint(v, endpoint, Caddy.Dns.DevSetup.IsOn), v);
    }

    /// <summary>The key and the password (netcup) or the token (the other kinds, in <paramref name="key"/>; the password must be empty). <paramref name="required"/> is false when empty means "keep the stored ones".</summary>
    public static void Secret(Validator v, string kind, string? key, string? password, bool required)
    {
        if (DnsKinds.IsToken(kind))
        {
            var token = (key ?? "").Trim();
            if (token.Length == 0) { if (required) v.Fail("apiKey", Validator.Required); }
            else if (!TokenRx().IsMatch(token) || kind == DnsKinds.Ionos && !token.Contains('.')) v.Fail("apiKey", Validator.NotValid);
            if (!string.IsNullOrEmpty(password)) v.Fail("apiPassword", Validator.NotValid);
            return;
        }
        if (required) { if (string.IsNullOrEmpty(key)) v.Fail("apiKey", Validator.Required); if (string.IsNullOrEmpty(password)) v.Fail("apiPassword", Validator.Required); }
        v.Text("apiKey", key, MaxSecret, min: required ? 1 : 0); v.Text("apiPassword", password, MaxSecret, min: required ? 1 : 0);
    }

    public static string SecretJson(string key, string password) => new System.Text.Json.Nodes.JsonObject { ["api_key"] = key, ["api_password"] = password }.ToJsonString();
}
