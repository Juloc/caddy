using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Base.Data;
using Caddy.Apps;
using Caddy.Proxy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The setup door as a real server answers it (ARCHITECTURE.md, section 16; TEST-01): the install file at the start, the first-start variables, the status codes and the shapes JulOS reads.</summary>
public sealed class SetupDoorTests
{
    private const string SetupKey = "made-up-setup-key-0001";

    private static string InstallWithEntry() => "{\"setup\":{\"name\":\"julos-setup\",\"key_hash\":\"" + Convert.ToHexStringLower(AppKeys.Hash(SetupKey)) + "\"}}";

    private static HttpRequestMessage Call(HttpMethod method, string path, string? key = SetupKey, string? json = null)
    {
        var request = new HttpRequestMessage(method, "/api/apps/v1" + path);
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return request;
    }

    private sealed class NoApply : ISetupApply
    {
        public int Runs;
        public Task<Base.Core.Result<ApplyOutcome>> ApplyForSetupAsync() { Runs++; return Task.FromResult<Base.Core.Result<ApplyOutcome>>(new ApplyOutcome(ApplyState.Applied, Guid.NewGuid(), null, null, [], [])); }
    }

    private static async Task<AppKit> Start(NoApply apply) => await AppKit.StartAsync(replace: s => s.AddSingleton<ISetupApply>(apply), background: false,
        before: k => { Directory.CreateDirectory(k.DataDir); File.WriteAllText(Path.Combine(k.DataDir, "install.json"), InstallWithEntry()); },
        configure: b => { b.Configuration["CADDY_DNS_CHECK"] = "off"; b.Configuration["CADDY_ACME_ISSUER"] = "internal"; b.Configuration["CADDY_BOOT_UPSTREAM"] = "julos:8080"; });

    [Fact]
    public async Task The_whole_first_setup_through_the_door()
    {
        var apply = new NoApply();
        await using var kit = await Start(apply);
        var c = kit.Client;

        // the start made the grant from the file and the settings from the variables; the file is gone for the base
        Assert.False(File.Exists(Path.Combine(kit.DataDir, "install.json")));
        var settings = await kit.App.Services.GetRequiredService<Base.Web.Settings.SettingsStore>().GetInstanceAsync();
        Assert.Equal(("\"internal\"", "\"julos:8080\""), (settings["acme.issuer"], settings["proxy.bootUpstream"]));

        // the setup grant may call the setup door and nothing else
        Assert.Equal(401, (int)(await c.SendAsync(Call(HttpMethod.Get, "/setup/domain", key: "another-key"))).StatusCode);
        foreach (var other in new[] { Call(HttpMethod.Get, "/routes"), Call(HttpMethod.Get, "/grant"), Call(HttpMethod.Get, "/proposal/todo"), Call(HttpMethod.Put, "/routes/os.example.com", json: "{}") })
            Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(Call(HttpMethod.Get, "/setup/domain"))).StatusCode);   // nothing asked yet

        // a body that is not valid: 400 with the code, and the door stays open
        var bad = await c.SendAsync(Call(HttpMethod.Post, "/setup/domain", json: """{"domain":"example.com","mode":"wildcard","provider":{"kind":"cloudflare","token":{}},"names":[{"label":"os","upstream":"julos:8080"}]}"""));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("provider_unsupported", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Call(HttpMethod.Post, "/setup/domain", json: "not json"))).StatusCode);

        // the setup: 202 {"setup":"running"}
        var ok = await c.SendAsync(Call(HttpMethod.Post, "/setup/domain", json: """{"domain":"example.test","mode":"names","names":[{"label":"os","upstream":"julos:8080"},{"label":"files","upstream":"192.0.2.10:9000"}]}"""));
        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        Assert.Equal("""{"setup":"running"}""", await ok.Content.ReadAsStringAsync());
        await kit.App.Services.GetRequiredService<SetupService>().LastRun!;
        Assert.Equal(1, apply.Runs);

        // once: setup_done
        var again = await c.SendAsync(Call(HttpMethod.Post, "/setup/domain", json: """{"domain":"example.org","mode":"names","names":[{"label":"os","upstream":"julos:8080"}]}"""));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("setup_done", (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // the steps: the shape JulOS reads
        var get = await c.SendAsync(Call(HttpMethod.Get, "/setup/domain"));
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("example.test", "names"), (body.GetProperty("domain").GetString(), body.GetProperty("mode").GetString()));
        Assert.Equal(["domain", "mode", "steps"], body.EnumerateObject().Select(p => p.Name));   // no "error" while nothing failed
        var steps = body.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal(["os.example.test", "files.example.test"], steps.Select(s => s.GetProperty("name").GetString()));
        Assert.All(steps, s => Assert.Equal(["name", "dns", "cert", "route"], s.EnumerateObject().Select(p => p.Name)));
        Assert.All(steps, s => Assert.Equal("seen", s.GetProperty("dns").GetString()));   // CADDY_DNS_CHECK=off

        // the grant is an installer on that domain now, and the same key works as one
        var grant = await (await c.SendAsync(Call(HttpMethod.Get, "/grant"))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("installer", 2), (grant.GetProperty("kind").GetString(), grant.GetProperty("used").GetInt32()));
        Assert.Equal(["example.test"], grant.GetProperty("domains").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Call(HttpMethod.Get, "/routes"))).StatusCode);
    }

    [Fact]
    public async Task Without_the_entry_and_the_variables_nothing_changes()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        Assert.Empty(await kit.App.Services.GetRequiredService<AppStore>().GrantsAsync());
        var settings = await kit.App.Services.GetRequiredService<Base.Web.Settings.SettingsStore>().GetInstanceAsync();
        Assert.False(settings.ContainsKey("acme.issuer"));
        Assert.False(settings.ContainsKey("proxy.bootUpstream"));
    }

    [Fact]
    public async Task The_variables_are_written_once_and_a_later_value_never_replaces_a_setting_that_is_there()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var store = kit.App.Services.GetRequiredService<Base.Web.Settings.SettingsStore>();
        await FirstStartSettings.ApplyAsync(k => k == "CADDY_ACME_ISSUER" ? "internal" : null, kit.Data, NullLogger.Instance);
        Assert.Equal("\"internal\"", (await store.GetInstanceAsync())["acme.issuer"]);
        await store.SetInstanceAsync("acme.issuer", "\"acme\"");   // the owner changes it
        await FirstStartSettings.ApplyAsync(k => k == "CADDY_ACME_ISSUER" ? "internal" : null, kit.Data, NullLogger.Instance);
        Assert.Equal("\"acme\"", (await store.GetInstanceAsync())["acme.issuer"]);
    }

    [Fact]
    public async Task The_proxys_question_is_answered_without_a_key_yes_for_an_address_and_a_boot_host_no_for_any_other_name()
    {
        await using var kit = await AppKit.StartAsync(background: false, configure: b => b.Configuration["CADDY_BOOT_ROUTES"] = "julos.local=julos:8080,caddy.julos.local=caddy-app:8080");
        async Task<HttpStatusCode> Ask(string domain) => (await kit.Client.GetAsync("/api/tls/ask?domain=" + Uri.EscapeDataString(domain))).StatusCode;
        Assert.Equal(HttpStatusCode.OK, await Ask("192.0.2.10"));
        Assert.Equal(HttpStatusCode.OK, await Ask("2001:db8::10"));
        Assert.Equal(HttpStatusCode.OK, await Ask("julos.local"));
        Assert.Equal(HttpStatusCode.Forbidden, await Ask("example.com"));
        Assert.Equal(HttpStatusCode.Forbidden, await Ask("evil.julos.local"));
        Assert.Equal(HttpStatusCode.Forbidden, (await kit.Client.GetAsync("/api/tls/ask")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await kit.Client.PostAsync("/api/tls/ask?domain=192.0.2.10", null)).StatusCode);
    }
}
