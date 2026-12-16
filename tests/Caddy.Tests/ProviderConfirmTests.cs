using System.Net;

namespace Caddy.Tests;

/// <summary>
/// The keys of a DNS provider are a step that reaches the DNS of the domains (AUTH-15, purpose <c>dns.provider</c>). The button of the page's form is the confirmation (decision 465: <c>Form.Confirms</c>), so the person presses once and no question comes in between;
/// the service still refuses a call without the press or with the press of another purpose (the same page then asks "Really?"), and a press is good for one call only.
/// </summary>
public sealed class ProviderConfirmTests
{
    private const string Press = "_confirms";

    private static async Task<(PagesKit Kit, Who Admin)> StartAsync()
    {
        var kit = await PagesKit.StartAsync();
        return (kit, await kit.AddPersonAsync("Test Admin", "admin"));
    }

    private static (string, string)[] Fields(string label, params (string, string)[] more) =>
        [("label", label), ("customerNumber", "12345"), ("endpoint", ""), ("apiKey", "made-up-key"), ("apiPassword", "made-up-password"), .. more];

    /// <summary>No press: the step did not run and the same page answers with base's "Really?" over it, whose form posts again with the purpose of the step.</summary>
    private static async Task AssertAsksReallyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("id=\"really-form\"", html);
        Assert.Contains($"name=\"{Press}\" value=\"dns.provider\"", html);
    }

    [Fact]
    public async Task The_forms_of_the_keys_carry_the_purpose_so_their_button_is_the_confirmation()
    {
        var (kit, admin) = await StartAsync();
        await using var _ = kit;
        var providerId = (await kit.Store.CreateProviderAsync("Main", "12345", "", "key", "pass")).Value.Id;
        Assert.Contains($"name=\"{Press}\" value=\"dns.provider\"", await kit.PageAsync("/providers/new", admin));
        Assert.Contains($"name=\"{Press}\" value=\"dns.provider\"", await kit.PageAsync($"/providers/{providerId}/edit", admin));
    }

    [Fact]
    public async Task A_new_provider_is_saved_by_one_press_and_never_without_it()
    {
        var (kit, admin) = await StartAsync();
        await using var _ = kit;

        // no press: the service refuses before anything is written, and the same page asks "Really?" over the form
        var refused = await kit.SendAsync("/providers/new", admin, Fields("Without"));
        Assert.Equal(HttpStatusCode.SeeOther, refused.StatusCode);
        await AssertAsksReallyAsync(refused);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_providers"));

        // the press of another purpose confirms nothing for this step
        var other = await kit.SendAsync("/providers/new", admin, Fields("Other", (Press, "people.delete")));
        await AssertAsksReallyAsync(other);
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_providers"));

        // the press of this purpose runs it, once, straight to the list: no confirm page
        var done = await kit.SendAsync("/providers/new", admin, Fields("With", (Press, "dns.provider")));
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.Equal("/providers", done.Headers.Location!.OriginalString.Split('?')[0]);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_providers where label = 'With'"));

        // the press stands for that one request: the same post without it asks again and writes nothing
        var again = await kit.SendAsync("/providers/new", admin, Fields("Twice"));
        await AssertAsksReallyAsync(again);
        Assert.Equal(1, await kit.ScalarAsync<long>("select count(*) from dns_providers"));
    }

    [Fact]
    public async Task A_press_without_the_token_of_the_session_or_from_another_origin_confirms_nothing()
    {
        var (kit, admin) = await StartAsync();
        await using var _ = kit;
        var fields = Fields("Forged", (Press, "dns.provider")).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2));
        var noToken = await kit.Client.SendAsync(kit.Post("/providers/new", admin, fields, token: null));
        var foreign = await kit.Client.SendAsync(kit.Post("/providers/new", admin, fields, origin: "http://evil.example"));
        Assert.Equal(0, await kit.ScalarAsync<long>("select count(*) from dns_providers"));   // neither post made a provider
        Assert.NotEqual("/providers", noToken.Headers.Location?.OriginalString.Split('?')[0]);
        Assert.NotEqual("/providers", foreign.Headers.Location?.OriginalString.Split('?')[0]);
    }

    [Fact]
    public async Task New_keys_for_a_provider_need_the_press_and_a_change_without_keys_needs_none()
    {
        var (kit, admin) = await StartAsync();
        await using var _ = kit;
        var id = (await kit.Store.CreateProviderAsync("Main", "12345", "", "key", "pass")).Value.Id;
        var sealedBefore = await kit.ScalarAsync<string>("select encode(secret_box, 'hex') from dns_providers where id = $1", id);

        // a rename without keys is a plain change: no step, no press
        var renamed = await kit.SendAsync($"/providers/{id}/edit", admin, ("label", "Renamed"), ("customerNumber", "12345"), ("endpoint", ""), ("apiKey", ""), ("apiPassword", ""));
        Assert.Equal("/providers", renamed.Headers.Location!.OriginalString.Split('?')[0]);
        Assert.Equal("Renamed", await kit.ScalarAsync<string>("select label from dns_providers where id = $1", id));

        // keys without the press: refused, the stored keys stay
        var refused = await kit.SendAsync($"/providers/{id}/edit", admin, ("label", "Renamed"), ("customerNumber", "12345"), ("endpoint", ""), ("apiKey", "new-key"), ("apiPassword", "new-password"));
        await AssertAsksReallyAsync(refused);
        Assert.Equal(sealedBefore, await kit.ScalarAsync<string>("select encode(secret_box, 'hex') from dns_providers where id = $1", id));

        // with the press: one press, the keys are replaced
        var done = await kit.SendAsync($"/providers/{id}/edit", admin, ("label", "Renamed"), ("customerNumber", "12345"), ("endpoint", ""), ("apiKey", "new-key"), ("apiPassword", "new-password"), (Press, "dns.provider"));
        Assert.Equal("/providers", done.Headers.Location!.OriginalString.Split('?')[0]);
        Assert.NotEqual(sealedBefore, await kit.ScalarAsync<string>("select encode(secret_box, 'hex') from dns_providers where id = $1", id));
    }
}
