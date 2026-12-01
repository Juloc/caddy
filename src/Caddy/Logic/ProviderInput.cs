using Base.Core;

namespace Caddy.Proxy;

/// <summary>What the services of the DNS providers check, once, for the create, the change and the new keys (moved as it was from the 0.x endpoints; the rules are those of <see cref="ProxyValidator"/>).</summary>
internal static class ProviderInput
{
    public static (string Label, string Customer, string Endpoint, Validator Check) Fields(string? label, string? customerNumber, string? endpoint)
    {
        var v = new Validator();
        var l = v.Text("label", label, 100);
        var customer = v.Text("customerNumber", customerNumber, 20); if (!ProxyValidator.IsCustomerNumber(customer)) v.Fail("customerNumber", Validator.NotValid);
        return (l, customer, ProxyInput.Endpoint(v, endpoint, Caddy.Dns.DevSetup.IsOn), v);
    }

    public static string SecretJson(string key, string password) => new System.Text.Json.Nodes.JsonObject { ["api_key"] = key, ["api_password"] = password }.ToJsonString();
}
