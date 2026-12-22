using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>
/// A small central sign-in for the tests: it speaks the standard (description, keys, token endpoint, logout tokens) and signs with a key made for the test,
/// so the whole flow runs without JulOS. It can also sign wrongly on purpose: another key, another issuer, another audience, an expired token.
/// </summary>
internal sealed class TestHub : IAsyncDisposable
{
    public const string ClientId = "startapp";
    public const string Secret = "test-hub-secret-0000";
    public const string Kid = "test-key-1";

    private sealed record Grant(string Challenge, string RedirectUri, Dictionary<string, object> Claims, ECDsa? SignWith, string? Alg);

    private readonly WebApplication _app;
    private readonly Dictionary<string, Grant> _grants = [];
    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public ECDsa OtherKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string Url { get; private set; } = "";
    public List<Dictionary<string, string>> TokenRequests { get; } = [];
    public string? AboutName { get; set; } = "Test Hub";

    /// <summary>The name JulOS publishes in its sign-in metadata (<c>julos_display_name</c>); null: the field is absent, as at a hub that does not publish it.</summary>
    public string? DisplayName { get; set; }
    /// <summary>The id of the hub's AI app as the description publishes it (<c>julos_ai_azp</c>); null: the field is absent.</summary>
    public string? AiAzp { get; set; } = "ai";
    /// <summary>How many times the description was fetched.</summary>
    public int DiscoveryRequests;
    /// <summary>What the description claims as issuer, when it is not the address it is served from.</summary>
    public string? ReportedIssuer { get; set; }

    /// <summary>The hub changed its signing key: the keys it publishes are now <see cref="OtherKey"/> under <see cref="RotatedKid"/> (a statement signed with <c>kid</c> <see cref="RotatedKid"/> and that key is the hub's; one signed with the old key is not).</summary>
    public bool Rotated { get; set; }
    public const string RotatedKid = "test-key-2";
    public int JwksRequests { get; private set; }

    // ---- the install link (decision 370, the hub's contract 5.2): POST /api/connect/token with {grant: "install", code, origin} ----

    public const string InstallKey = "cak_install_key_0000000000000000", InstallAiKey = "cak_install_ai_0000000000000000", InstallSecret = "install-client-secret-0000";
    /// <summary>The code the hub accepts, once, for <see cref="InstallOrigin"/> (the shape of the real one: <c>jos_inst_</c> and 43 characters).</summary>
    public string InstallCode { get; set; } = "jos_inst_" + "Abcdefghijklmnopqrstuvwxyz0123456789ABCDEFG";
    public string InstallOrigin { get; set; } = "https://app.example";
    /// <summary>The origin the hub calls itself in its answer (<c>base</c> and the sign-in issuer); the tests reach it under another name.</summary>
    public string InstallBase { get; set; } = "https://hub.example";
    /// <summary>What <c>signin.issuer</c> says when it is not <see cref="InstallBase"/>.</summary>
    public string? InstallIssuer { get; set; }
    public bool InstallKeyKept { get; set; }
    public bool InstallAiKeyKept { get; set; }
    public bool InstallWithAi { get; set; } = true;
    public string InstallAiBase { get; set; } = "https://ai.example";
    public string[] InstallScopes { get; set; } = ["signin", "ai", "tools"];
    public bool InstallUsed { get; set; }
    /// <summary>The key and the AI key the next exchange makes (a re-link makes new ones): the constants unless a test sets them.</summary>
    public string NextKey { get; set; } = InstallKey;
    public string NextAiKey { get; set; } = InstallAiKey;
    public List<(string Body, string? Authorization)> InstallRequests { get; } = [];

    private TestHub() => _app = WebApplication.CreateSlimBuilder().Build();

    public static async Task<TestHub> StartAsync()
    {
        var hub = new TestHub();
        await hub.RunAsync();
        return hub;
    }

    private static string B64(byte[] bytes) => Base64UrlEncoder.Encode(bytes);

    private async Task RunAsync()
    {
        // WebApplication cannot be changed after Build(); a fresh builder carries the routes
        await _app.DisposeAsync();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        Map(app);
        await app.StartAsync();
        Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        _running = app;
    }

    private WebApplication? _running;

    private void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/.well-known/openid-configuration", () => { Interlocked.Increment(ref DiscoveryRequests); return Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = ReportedIssuer ?? Url, ["authorization_endpoint"] = Url + "/oidc/authorize", ["token_endpoint"] = Url + "/oidc/token", ["jwks_uri"] = Url + "/oidc/jwks",
            ["end_session_endpoint"] = Url + "/oidc/end-session", ["code_challenge_methods_supported"] = new[] { "S256" },
        }.Concat(DisplayName is null ? [] : [new KeyValuePair<string, object>("julos_display_name", DisplayName)]).Concat(AiAzp is null ? [] : [new KeyValuePair<string, object>("julos_ai_azp", AiAzp)]).ToDictionary()); });
        app.MapGet("/oidc/jwks", () =>
        {
            JwksRequests++;
            var p = (Rotated ? OtherKey : Key).ExportParameters(false);
            return Results.Json(new { keys = new[] { new { kty = "EC", crv = "P-256", x = B64(p.Q.X!), y = B64(p.Q.Y!), kid = Rotated ? RotatedKid : Kid, use = "sig", alg = "ES256" } } });
        });
        app.MapPost("/api/connect/token", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            var body = await reader.ReadToEndAsync();
            InstallRequests.Add((body, ctx.Request.Headers.Authorization.Count == 0 ? null : ctx.Request.Headers.Authorization.ToString()));
            IResult Refused() => Results.Json(new { error = new { code = "invalid_grant", message = "no" } }, statusCode: 400);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Text("grant") != "install" || InstallUsed) return Refused();
            InstallUsed = true;                       // the code is single use; a wrong origin burns it, as at the real hub
            if (Text("code") != InstallCode || Text("origin") != InstallOrigin) return Refused();
            var answer = new Dictionary<string, object?>
            {
                ["appId"] = "app-install-1", ["scopes"] = InstallScopes, ["base"] = InstallBase,
                ["signin"] = new { issuer = InstallIssuer ?? InstallBase, clientId = "installed-app", clientSecret = InstallSecret },
            };
            if (InstallKeyKept) answer["keyKept"] = true; else answer["key"] = NextKey;
            if (InstallWithAi) answer["ai"] = InstallAiKeyKept ? new { @base = InstallAiBase, keyKept = true } : (object)new { @base = InstallAiBase, key = NextAiKey };
            return Results.Json(answer);
        });
        app.MapGet("/api/about", () => AboutName is null ? Results.Unauthorized() : Results.Json(new { name = AboutName }));
        app.MapPost("/oidc/token", async (HttpContext ctx) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var posted = form.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
            TokenRequests.Add(posted);
            var basic = ctx.Request.Headers.Authorization.ToString();
            var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ClientId}:{Secret}"));
            if (basic != expected) return Results.Json(new { error = "invalid_client" }, statusCode: 401);
            if (!_grants.Remove(posted.GetValueOrDefault("code", ""), out var g)) return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            var challenge = B64(SHA256.HashData(Encoding.ASCII.GetBytes(posted.GetValueOrDefault("code_verifier", ""))));
            if (challenge != g.Challenge || posted.GetValueOrDefault("redirect_uri") != g.RedirectUri) return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            LastIdToken = Sign(g.Claims, g.SignWith ?? Key, g.Alg, "JWT");
            return Results.Json(new { id_token = LastIdToken, access_token = "unused", token_type = "Bearer", expires_in = 300 });
        });
    }

    /// <summary>The ID token the hub gave out last.</summary>
    public string? LastIdToken { get; private set; }

    private string Sign(Dictionary<string, object> claims, ECDsa key, string? alg, string typ, string? kid = null)
    {
        var payload = JsonSerializer.Serialize(claims);
        var handler = new JsonWebTokenHandler();
        if (alg == "none") return B64(Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"typ\":\"JWT\"}")) + "." + B64(Encoding.UTF8.GetBytes(payload)) + ".";
        SigningCredentials credentials = alg == "HS256"
            ? new SigningCredentials(new SymmetricSecurityKey(SHA256.HashData(Encoding.UTF8.GetBytes(Url))) { KeyId = Kid }, SecurityAlgorithms.HmacSha256)
            : new SigningCredentials(new ECDsaSecurityKey(key) { KeyId = kid ?? Kid }, SecurityAlgorithms.EcdsaSha256);
        return handler.CreateToken(payload, credentials, new Dictionary<string, object> { ["typ"] = typ });
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// What the browser does at the hub: takes the address the app sent it to, signs the person in, and returns the address the hub sends the browser back to.
    /// <paramref name="tamper"/> changes the claims of the ID token before it is signed (a wrong nonce, issuer, audience, an old expiry ...).
    /// </summary>
    public string Authorize(string authorizeUrl, string sub, string? role, string? name = "anna", string sid = "sid-1", Action<Dictionary<string, object>>? tamper = null,
        ECDsa? signWith = null, string? alg = null)
    {
        var uri = new Uri(authorizeUrl);
        var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal(Url + "/oidc/authorize", uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("code", q["response_type"]);
        Assert.Equal(ClientId, q["client_id"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("openid profile", q["scope"]);
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Url, ["sub"] = sub, ["aud"] = ClientId, ["iat"] = Now(), ["exp"] = Now() + 300, ["auth_time"] = Now(),
            ["nonce"] = q["nonce"]!, ["sid"] = sid, ["amr"] = new[] { "pwd", "otp" },
        };
        if (name is not null) { claims["name"] = name; claims["preferred_username"] = name; }
        if (role is not null) claims["role"] = role;
        tamper?.Invoke(claims);
        var code = Rnd.Hex();
        _grants[code] = new Grant(q["code_challenge"]!, q["redirect_uri"]!, claims, signWith, alg);
        return q["redirect_uri"] + "?code=" + code + "&state=" + Uri.EscapeDataString(q["state"]!) + "&iss=" + Uri.EscapeDataString(Url);
    }

    /// <summary>A logout token as the hub sends it to the registered address.</summary>
    public string LogoutToken(string? sid, string? sub = null, string? jti = null, Action<Dictionary<string, object>>? tamper = null, ECDsa? signWith = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Url, ["aud"] = ClientId, ["iat"] = Now(), ["exp"] = Now() + 120, ["jti"] = jti ?? Rnd.Hex(),
            ["events"] = new Dictionary<string, object> { ["http://schemas.openid.net/event/backchannel-logout"] = new Dictionary<string, object>() },
        };
        if (sid is not null) claims["sid"] = sid;
        if (sub is not null) claims["sub"] = sub;
        tamper?.Invoke(claims);
        return Sign(claims, signWith ?? Key, null, "logout+jwt");
    }

    /// <summary>
    /// The hub's signed statement for a tool call, as JulOS will sign it (SEC-07, TOOL-03): ES256, header <c>typ</c> <c>tool+jwt</c>, the claims of the agreement. <paramref name="arguments"/> is the arguments of the call as JSON text (their fingerprint goes into <c>args</c>).
    /// Everything can be made wrong on purpose: the claims through <paramref name="tamper"/> (set or remove one), the key, the <c>kid</c>, the <c>typ</c>, the algorithm.
    /// </summary>
    public string Statement(string sub, string tool, string arguments = "{}", string mode = "read", string azp = "ai", string audience = "http://localhost", Action<Dictionary<string, object>>? tamper = null,
        ECDsa? signWith = null, string? kid = null, string typ = "tool+jwt", string? alg = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Url, ["aud"] = audience, ["sub"] = sub, ["azp"] = azp, ["cli"] = new Dictionary<string, object> { ["id"] = "claude-code", ["name"] = "Claude Code" },
            ["tool"] = tool, ["args"] = Base.Web.ToolArgs.Fingerprint(arguments), ["mode"] = mode, ["jti"] = Rnd.Hex(), ["iat"] = Now(), ["exp"] = Now() + 60,
        };
        tamper?.Invoke(claims);
        return Sign(claims, signWith ?? (Rotated ? OtherKey : Key), alg, typ, kid ?? (Rotated ? RotatedKid : Kid));
    }

    /// <summary>An ID token the way the hub signs one (typ JWT), for the test that it is no statement. The nonce is made up.</summary>
    public string IdTokenFor(string sub, string audience, string? typ = "JWT", Action<Dictionary<string, object>>? tamper = null)
    {
        var claims = new Dictionary<string, object> { ["iss"] = Url, ["sub"] = sub, ["aud"] = audience, ["iat"] = Now(), ["exp"] = Now() + 60, ["nonce"] = "n-0000", ["sid"] = "sid-1" };
        tamper?.Invoke(claims);
        return Sign(claims, Key, null, typ ?? "JWT");
    }

    public async ValueTask DisposeAsync()
    {
        if (_running is not null) await _running.DisposeAsync();
        Key.Dispose(); OtherKey.Dispose();
    }

    /// <summary>The hub goes away (the port stays closed): for the test of an unreachable hub.</summary>
    public async Task StopAsync()
    {
        if (_running is not null) { await _running.StopAsync(); await _running.DisposeAsync(); _running = null; }
    }
}

internal static class Rnd
{
    public static string Hex() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}
