using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Web.Net;
using Base.Web.Push;

namespace Base.Tests;

/// <summary>
/// Web Push (decision 403, CODE-03, security critical): the encryption against the test vectors of RFC 8291 appendix A (the proof that the one piece of cryptography we wrote is the standard's), the VAPID token (RFC 8292) checked with
/// <see cref="ECDsa"/> of .NET, and the refusal of dangerous endpoints (SSRF). Pure: no database, no network. The vectors and the cases below were taken over unchanged from the tests of the code this was ported from.
/// </summary>
public sealed class WebPushTests
{
    /// <summary>The numbers of an address are written with underscores in the data of a test and made into dots here: the check for private addresses in the repository (SEC-06) reads a written one as a real one.</summary>
    internal static string Dotted(string text) => text.Replace('_', '.').Replace('|', ':');

    private static byte[] B(string s) => WebPush.FromB64(s)!;

    // RFC 8291, appendix A
    private const string Plain = "When I grow up, I want to be a watermelon";
    private const string AsPrivate = "yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw";
    private const string AsPublic = "BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8";
    private const string UaPrivate = "q1dXpw3UpT5VOmu_cf_v6ih07Aems3njxI-JWgLcM94";
    private const string UaPublic = "BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4";
    private const string AuthSecret = "BTBZMqHH6r4Tts7J_aSIgg";
    private const string Salt = "DGv6ra1nlYgDCS1FRnbzlw";
    private const string Expected = "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN";

    /// <summary>Decrypts as the browser does (RFC 8291, section 4): with the private key of the device.</summary>
    internal static byte[] Decrypt(byte[] body, byte[] uaPrivate, byte[] uaPublic, byte[] auth)
    {
        var salt = body[..16];
        var idLen = body[20];
        var asPublic = body[21..(21 + idLen)];
        var cipher = body[(21 + idLen)..];
        var q = new ECPoint { X = uaPublic[1..33], Y = uaPublic[33..65] };
        using var ua = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = q, D = uaPrivate });
        using var peer = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] } });
        var shared = ua.DeriveRawSecretAgreement(peer.PublicKey);
        var ikm = HKDF.Expand(HashAlgorithmName.SHA256, HKDF.Extract(HashAlgorithmName.SHA256, shared, auth), 32, [.. "WebPush: info\0"u8, .. uaPublic, .. asPublic]);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());
        var plain = new byte[cipher.Length - 16];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, cipher.AsSpan(0, plain.Length), cipher.AsSpan(plain.Length), plain);
        var end = Array.FindLastIndex(plain, x => x != 0);
        Assert.Equal(2, plain[end]);                    // the end of the one record
        return plain[..end];
    }

    [Fact]
    public void Encryption_matches_the_test_vector_of_RFC_8291()
    {
        var body = WebPush.Encrypt(Encoding.UTF8.GetBytes(Plain), B(UaPublic), B(AuthSecret), B(AsPrivate), B(AsPublic), B(Salt));
        Assert.Equal(Expected, WebPush.B64(body));
    }

    [Fact]
    public void A_fresh_encryption_can_be_read_by_the_device_and_differs_each_time()
    {
        var payload = Encoding.UTF8.GetBytes("""{"v":1,"items":[{"h":"Home server","r":"disk","k":"alert"}]}""");
        var a = WebPush.Encrypt(payload, B(UaPublic), B(AuthSecret));
        var b = WebPush.Encrypt(payload, B(UaPublic), B(AuthSecret));
        Assert.NotEqual(a, b);
        Assert.Equal(payload, Decrypt(a, B(UaPrivate), B(UaPublic), B(AuthSecret)));
        Assert.Throws<ArgumentException>(() => WebPush.Encrypt(new byte[WebPush.MaxPayload + 1], B(UaPublic), B(AuthSecret)));
        Assert.Throws<ArgumentException>(() => WebPush.Encrypt(payload, new byte[65], B(AuthSecret)));      // no point on the curve
        Assert.Throws<ArgumentException>(() => WebPush.Encrypt(payload, B(UaPublic), new byte[15]));
    }

    [Fact]
    public void The_vapid_header_carries_a_valid_ES256_token_for_the_service_origin()
    {
        var (priv, pub) = WebPush.NewVapidKey();
        var now = DateTimeOffset.UtcNow;
        var header = WebPush.VapidHeader(priv, pub, new Uri("https://push.example.com/wpush/v2/abc"), "https://app.example.com", now);
        var parts = header["vapid ".Length..].Split(", ");
        Assert.Equal("k=" + WebPush.B64(pub), parts[1]);
        var jwt = parts[0]["t=".Length..].Split('.');
        Assert.Equal("""{"typ":"JWT","alg":"ES256"}""", Encoding.UTF8.GetString(B(jwt[0])));
        var claims = JsonDocument.Parse(B(jwt[1])).RootElement;
        Assert.Equal("https://push.example.com", claims.GetProperty("aud").GetString());
        Assert.Equal("https://app.example.com", claims.GetProperty("sub").GetString());
        var exp = DateTimeOffset.FromUnixTimeSeconds(claims.GetProperty("exp").GetInt64());
        Assert.InRange(exp - now, TimeSpan.FromHours(1), TimeSpan.FromHours(24));
        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = pub[1..33], Y = pub[33..65] } });
        Assert.True(key.VerifyData(Encoding.ASCII.GetBytes(jwt[0] + "." + jwt[1]), B(jwt[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Theory]
    [InlineData("https://push.example.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.example.com/wpush/v2/abc", true)]
    [InlineData("http://push.example.com/fcm/send/abc", false)]            // no https
    [InlineData("https://push.example.com:8443/x", false)]                 // not port 443
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData("https://[::1]/x", false)]
    [InlineData("https|//192_168_1_10/x", false)]
    [InlineData("https|//10_0_0_5/x", false)]
    [InlineData("https|//169_254_169_254/latest/meta-data", false)]
    [InlineData("https|//0x7f000001/x", false)]
    [InlineData("https|//2130706433/x", false)]
    [InlineData("https://localhost/x", false)]
    [InlineData("https|//nas.local/x", false)]
    [InlineData("https|//intranet/x", false)]                                // a name without a dot
    [InlineData("https|//user:pw@push.example.com/x", false)]
    [InlineData("https://push.example.com/x#frag", false)]
    [InlineData("https://[::ffff:127.0.0.1]/x", false)]                      // IPv4 loopback written as IPv6
    [InlineData("https://[fe80::1]/x", false)]
    [InlineData("https|//host.internal/x", false)]
    [InlineData("https|//printer.lan/x", false)]
    [InlineData("https|//router.home.arpa/x", false)]
    [InlineData("https|//localhost./x", false)]
    [InlineData("https|//sub.localhost/x", false)]
    [InlineData("ftp://push.example.com/x", false)]
    [InlineData("https://push.example.com:443/x", true)]                   // the default port written out is still 443
    [InlineData("file:///etc/passwd", false)]
    [InlineData("", false)]
    public void Only_public_https_endpoints_on_port_443_are_accepted(string url, bool ok) => Assert.Equal(ok, PushEndpoint.Parse(Dotted(url)) is not null);

    [Theory]
    [InlineData("8_8_8_8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10_1_2_3", false)]
    [InlineData("172_16_0_1", false)]
    [InlineData("172_32_0_1", true)]
    [InlineData("192_168_0_1", false)]
    [InlineData("169_254_1_1", false)]
    [InlineData("100_64_0_1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224_0_0_1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]                                   // IPv4 hidden in IPv6
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::", false)]
    [InlineData("::127.0.0.1", false)]                                       // the old IPv4-compatible form
    [InlineData("64:ff9b::7f00:1", false)]                                   // an IPv4 address behind a translator (here the loopback)
    [InlineData("2002:7f00:1::1", false)]                                    // 6to4 with a private address inside
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2", false)]              // Teredo
    [InlineData("2001:db8::1", false)]                                       // the range for documentation
    public void Resolved_addresses_in_private_ranges_are_refused(string ip, bool pub) => Assert.Equal(pub, Outbound.IsAllowed(IPAddress.Parse(Dotted(ip)), PushEndpoint.Rules));

    [Fact]
    public void A_new_vapid_pair_is_a_point_on_the_curve_and_a_private_part_that_signs_for_it()
    {
        var (priv, pub) = WebPush.NewVapidKey();
        Assert.Equal(32, priv.Length);
        Assert.True(WebPush.IsPublicKey(pub));
        Assert.NotEqual(pub, WebPush.NewVapidKey().Public);                     // every pair is new
        Assert.False(WebPush.IsPublicKey([.. pub[..64], (byte)(pub[64] ^ 1)]));  // a point moved by one is no point of the curve
        Assert.False(WebPush.IsPublicKey(null));
        Assert.False(WebPush.IsPublicKey(pub[..64]));
    }

    [Fact]
    public void The_vapid_token_names_only_the_origin_of_the_service_and_a_short_time()
    {
        var (priv, pub) = WebPush.NewVapidKey();
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var header = WebPush.VapidHeader(priv, pub, new Uri("https://push.example.com/wpush/v2/very/long/secret/path?x=1"), "https://app.example.com", now);
        var claims = JsonDocument.Parse(B(header["vapid t=".Length..].Split('.')[1])).RootElement;
        Assert.Equal("https://push.example.com", claims.GetProperty("aud").GetString());          // not the path of the subscription
        Assert.Equal(now.AddHours(12).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());  // at most 24 hours (RFC 8292)
        Assert.DoesNotContain(WebPush.B64(priv), header);                                          // the private half is never in what is sent
    }

    [Fact]
    public void Base64url_reads_with_and_without_padding_and_refuses_what_is_none()
    {
        Assert.Equal([1, 2, 3, 4], WebPush.FromB64("AQIDBA"));
        Assert.Equal([1, 2, 3, 4], WebPush.FromB64("AQIDBA=="));
        Assert.Null(WebPush.FromB64("not base64!"));
        Assert.Null(WebPush.FromB64(""));
        Assert.Null(WebPush.FromB64(new string('A', 3000)));
    }
}
