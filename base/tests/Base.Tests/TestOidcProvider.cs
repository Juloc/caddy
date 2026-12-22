using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Base.Tests;

/// <summary>
/// A small OpenID Connect provider for the tests of the outside sign-in (AUTH-19): a description, keys (RSA and EC, made for the test by the library, nothing real), a token endpoint that checks the client secret (Basic or in the form) and PKCE, and logout tokens.
/// Its issuer has a path, as real ones do. It can sign wrongly on purpose (another key, "none", HS256, another issuer, audience, nonce, an old expiry), rotate its keys and say it takes only <c>client_secret_post</c>.
/// </summary>
internal sealed class TestOidcProvider : IAsyncDisposable
{
    public const string ClientId = "outside-app";
    public const string Secret = "outside-secret-0000";
    public const string EcKid = "ec-1", RsaKid = "rsa-1", NewKid = "ec-2";

    private sealed record Grant(string Challenge, string RedirectUri, Dictionary<string, object> Claims, SigningCredentials? Credentials);

    private WebApplication? _running;
    private readonly Dictionary<string, Grant> _grants = [];
    public ECDsa EcKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public RSA RsaKey { get; } = RSA.Create(2048);
    public ECDsa OtherKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public string Url { get; private set; } = "";

    /// <summary>The issuer: an address with a path.</summary>
    public string Issuer => Url + "/realm";

    /// <summary>What the description and the tokens say as issuer when it is not <see cref="Issuer"/> (a trailing slash, another provider).</summary>
    public string? ReportedIssuer { get; set; }

    /// <summary>The provider says it takes the client secret only in the form.</summary>
    public bool PostOnly { get; set; }

    /// <summary>The provider has no end-session address.</summary>
    public bool NoEndSession { get; set; }

    /// <summary>An address the description gives instead of the provider's own (a hostile or a wrong one).</summary>
    public Dictionary<string, string> Override { get; } = [];

    /// <summary>The keys it publishes now are <see cref="OtherKey"/> as <see cref="NewKid"/> (the old ones are gone).</summary>
    public bool Rotated { get; set; }

    public int JwksRequests, DiscoveryRequests;
    public List<(string? Authorization, Dictionary<string, string> Form)> TokenRequests { get; } = [];
    public string? LastIdToken { get; private set; }

    public static async Task<TestOidcProvider> StartAsync()
    {
        var p = new TestOidcProvider();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        p.Map(app);
        await app.StartAsync();
        p.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        p._running = app;
        return p;
    }

    private static string B64(byte[] bytes) => Base64UrlEncoder.Encode(bytes);

    private void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/realm/.well-known/openid-configuration", () =>
        {
            Interlocked.Increment(ref DiscoveryRequests);
            var doc = new Dictionary<string, object>
            {
                ["issuer"] = ReportedIssuer ?? Issuer, ["authorization_endpoint"] = Url + "/realm/authorize", ["token_endpoint"] = Url + "/realm/token", ["jwks_uri"] = Url + "/realm/jwks",
                ["code_challenge_methods_supported"] = new[] { "S256" }, ["id_token_signing_alg_values_supported"] = new[] { "RS256", "ES256" },
                ["token_endpoint_auth_methods_supported"] = PostOnly ? new[] { "client_secret_post" } : new[] { "client_secret_basic", "client_secret_post" },
            };
            if (!NoEndSession) doc["end_session_endpoint"] = Url + "/realm/logout";
            foreach (var (name, address) in Override) doc[name] = address;
            return Results.Json(doc);
        });
        app.MapGet("/realm/jwks", () =>
        {
            Interlocked.Increment(ref JwksRequests);
            if (Rotated) { var o = OtherKey.ExportParameters(false); return Results.Json(new { keys = new[] { (object)new { kty = "EC", crv = "P-256", x = B64(o.Q.X!), y = B64(o.Q.Y!), kid = NewKid, use = "sig", alg = "ES256" } } }); }
            var e = EcKey.ExportParameters(false); var r = RsaKey.ExportParameters(false);
            return Results.Json(new
            {
                keys = new object[]
                {
                    new { kty = "EC", crv = "P-256", x = B64(e.Q.X!), y = B64(e.Q.Y!), kid = EcKid, use = "sig", alg = "ES256" },
                    new { kty = "RSA", n = B64(r.Modulus!), e = B64(r.Exponent!), kid = RsaKid, use = "sig", alg = "RS256" },
                },
            });
        });
        app.MapPost("/realm/token", async (HttpContext ctx) =>
        {
            var form = (await ctx.Request.ReadFormAsync()).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
            var basic = ctx.Request.Headers.Authorization.Count == 0 ? null : ctx.Request.Headers.Authorization.ToString();
            TokenRequests.Add((basic, form));
            var good = PostOnly
                ? basic is null && form.GetValueOrDefault("client_id") == ClientId && form.GetValueOrDefault("client_secret") == Secret
                : basic == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ClientId}:{Secret}")) && !form.ContainsKey("client_secret");
            if (!good) return Results.Json(new { error = "invalid_client" }, statusCode: 401);
            if (!_grants.Remove(form.GetValueOrDefault("code", ""), out var g)) return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            if (B64(SHA256.HashData(Encoding.ASCII.GetBytes(form.GetValueOrDefault("code_verifier", "")))) != g.Challenge || form.GetValueOrDefault("redirect_uri") != g.RedirectUri) return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            LastIdToken = Sign(g.Claims, g.Credentials);
            return Results.Json(new { id_token = LastIdToken, access_token = "unused", token_type = "Bearer", expires_in = 300 });
        });
    }

    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public SigningCredentials Ec(string kid = EcKid) => new(new ECDsaSecurityKey(EcKey) { KeyId = kid }, SecurityAlgorithms.EcdsaSha256);
    public SigningCredentials Rsa(string kid = RsaKid) => new(new RsaSecurityKey(RsaKey) { KeyId = kid }, SecurityAlgorithms.RsaSha256);
    public SigningCredentials Other(string kid = EcKid) => new(new ECDsaSecurityKey(OtherKey) { KeyId = kid }, SecurityAlgorithms.EcdsaSha256);
    public SigningCredentials Hs256() => new(new SymmetricSecurityKey(SHA256.HashData(Encoding.UTF8.GetBytes(Url))) { KeyId = EcKid }, SecurityAlgorithms.HmacSha256);

    /// <summary>The token as a compact JWT; <paramref name="credentials"/> null means an unsigned one ("alg":"none").</summary>
    public string Sign(Dictionary<string, object> claims, SigningCredentials? credentials, string typ = "JWT")
    {
        var payload = JsonSerializer.Serialize(claims);
        if (credentials is null) return B64(Encoding.UTF8.GetBytes($"{{\"alg\":\"none\",\"typ\":\"{typ}\"}}")) + "." + B64(Encoding.UTF8.GetBytes(payload)) + ".";
        return new JsonWebTokenHandler().CreateToken(payload, credentials, new Dictionary<string, object> { ["typ"] = typ });
    }

    /// <summary>
    /// What the browser does at the provider: takes the address the app sent it to, signs the person in, and returns the address the provider sends the browser back to. <paramref name="tamper"/> changes the claims of the ID token before it is signed;
    /// <paramref name="credentials"/> signs it (default: the EC key).
    /// </summary>
    public string Authorize(string authorizeUrl, string sub, string? role = "member", string? name = "anna", string? sid = "sid-1", Action<Dictionary<string, object>>? tamper = null, SigningCredentials? credentials = null, bool unsigned = false)
    {
        var uri = new Uri(authorizeUrl);
        var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal(Url + "/realm/authorize", uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("code", q["response_type"]);
        Assert.Equal(ClientId, q["client_id"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("openid profile email roles", q["scope"]);
        var claims = new Dictionary<string, object>
        {
            ["iss"] = ReportedIssuer ?? Issuer, ["sub"] = sub, ["aud"] = ClientId, ["iat"] = Now(), ["exp"] = Now() + 300, ["auth_time"] = Now(), ["nonce"] = q["nonce"]!,
        };
        if (sid is not null) claims["sid"] = sid;
        if (name is not null) { claims["name"] = name; claims["preferred_username"] = name; }
        if (role is not null) claims["role"] = role;
        tamper?.Invoke(claims);
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _grants[code] = new Grant(q["code_challenge"]!, q["redirect_uri"]!, claims, unsigned ? null : credentials ?? Ec());
        return q["redirect_uri"] + "?code=" + code + "&state=" + Uri.EscapeDataString(q["state"]!) + "&iss=" + Uri.EscapeDataString(Issuer);
    }

    /// <summary>A logout token as the provider's server sends it.</summary>
    public string LogoutToken(string? sid, string? sub = null, string? jti = null, Action<Dictionary<string, object>>? tamper = null, SigningCredentials? credentials = null, string? typ = "logout+jwt")
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = ReportedIssuer ?? Issuer, ["aud"] = ClientId, ["iat"] = Now(), ["exp"] = Now() + 120, ["jti"] = jti ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),
            ["events"] = new Dictionary<string, object> { ["http://schemas.openid.net/event/backchannel-logout"] = new Dictionary<string, object>() },
        };
        if (sid is not null) claims["sid"] = sid;
        if (sub is not null) claims["sub"] = sub;
        tamper?.Invoke(claims);
        return typ is null ? SignNoType(claims) : Sign(claims, credentials ?? Ec(), typ);
    }

    /// <summary>A token whose header has no <c>typ</c> at all (the library always writes one): signed with the EC key by the platform's own call.</summary>
    private string SignNoType(Dictionary<string, object> claims)
    {
        var signingInput = B64(Encoding.UTF8.GetBytes($"{{\"alg\":\"ES256\",\"kid\":\"{EcKid}\"}}")) + "." + B64(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(claims)));
        return signingInput + "." + B64(EcKey.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    public async ValueTask DisposeAsync()
    {
        if (_running is not null) await _running.DisposeAsync();
        EcKey.Dispose(); RsaKey.Dispose(); OtherKey.Dispose();
    }
}
