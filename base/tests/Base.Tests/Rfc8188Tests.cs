using Base.Accounts;
using Base.Web.Backup;

namespace Base.Tests;

/// <summary>The one implementation of RFC 8188 (aes128gcm) against the test vectors of its sections 3.1 and 3.2, and the rules of the streaming reader (decision 792).</summary>
public class Rfc8188Tests
{
    private static byte[] B(string s) => WebPush.FromB64(s)!;
    private static readonly byte[] Walrus = "I am the walrus"u8.ToArray();
    private const string Vector31 = "I1BsxtFttlv3u_Oo94xnmwAAEAAA-NAVub2qFgBEuQKRapoZu-IxkIva3MEB1PD-ly8Thjg";
    private const string Vector32 = "uNCkWiNYzKTnBN9ji3-qWAAAABkCYTHOG8chz_gnvgOqdGYovxyjuqRyJFjEDyoF1Fvkj6hQPdPHI51OEUKEpgz3SsLWIqS_uA";

    private static async Task<byte[]> DecryptAsync(byte[] data, byte[] ikm, uint max = 1 << 20)
    {
        using var output = new MemoryStream();
        await Rfc8188.DecryptAsync(new MemoryStream(data), output, ikm, max, CancellationToken.None);
        return output.ToArray();
    }

    [Fact]
    public async Task RFC_8188_section_3_1_one_record_encrypts_and_decrypts_to_the_exact_bytes()
    {
        var ikm = B("yqdlZ-tYemfogSmv7Ws5PQ");
        var encrypted = Rfc8188.Encrypt(ikm, B("I1BsxtFttlv3u_Oo94xnmw"), 4096, [], Walrus);
        Assert.Equal(B(Vector31), encrypted);
        Assert.Equal(Walrus, await DecryptAsync(B(Vector31), ikm));
        using var viaStream = new MemoryStream();
        await Rfc8188.EncryptAsync(new MemoryStream(Walrus), viaStream, ikm, B("I1BsxtFttlv3u_Oo94xnmw"), 4096, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.Equal(B(Vector31), viaStream.ToArray());
    }

    [Fact]
    public async Task RFC_8188_section_3_2_two_records_with_a_key_id_and_padding_encrypt_and_decrypt_to_the_exact_bytes()
    {
        var ikm = B("BO3ZVPxUlnLORbVGMpbT1Q");
        var salt = B("uNCkWiNYzKTnBN9ji3-qWA");
        var keyId = "a1"u8.ToArray();
        Assert.Equal(B(Vector32), Rfc8188.Encrypt(ikm, salt, 25, keyId, Walrus, padding: 1));
        using var viaStream = new MemoryStream();
        await Rfc8188.EncryptAsync(new MemoryStream(Walrus), viaStream, ikm, salt, 25, keyId, CancellationToken.None, padding: 1);
        Assert.Equal(B(Vector32), viaStream.ToArray());
        Assert.Equal(Walrus, await DecryptAsync(B(Vector32), ikm));
    }

    [Fact]
    public async Task The_reader_refuses_a_missing_last_record_a_swapped_or_repeated_record_a_flipped_bit_a_wrong_key_and_a_tail()
    {
        var ikm = B("BO3ZVPxUlnLORbVGMpbT1Q");
        var v = B(Vector32);                       // header 23, records of 25 and 24 bytes
        async Task<string> Code(byte[] data, byte[]? key = null) =>
            (await Assert.ThrowsAsync<Rfc8188Exception>(() => DecryptAsync(data, key ?? ikm))).Kind;

        Assert.Equal(Rfc8188Exception.Truncated, await Code(v[..48]));                       // the last record dropped
        Assert.Equal(Rfc8188Exception.Truncated, await Code(v[..30]));                       // a record cut short
        Assert.Equal(Rfc8188Exception.Truncated, await Code(v[..10]));                       // the header cut
        Assert.Equal(Rfc8188Exception.Truncated, await Code([]));
        var swapped = v[..23].Concat(v[48..]).Concat(v[23..48]).ToArray();
        Assert.Equal(Rfc8188Exception.Corrupt, await Code(swapped));
        var repeated = v[..48].Concat(v[23..48]).Concat(v[48..]).ToArray();
        Assert.Equal(Rfc8188Exception.Corrupt, await Code(repeated));
        var flipped = (byte[])v.Clone();
        flipped[30] ^= 1;
        Assert.Equal(Rfc8188Exception.Corrupt, await Code(flipped));
        Assert.Equal(Rfc8188Exception.Corrupt, await Code(v, B("yqdlZ-tYemfogSmv7Ws5PQ")));
        Assert.Equal(Rfc8188Exception.Corrupt, await Code([.. v, 1, 2, 3]));
        var bad = (byte[])v.Clone();
        bad[19] = 17;                                                                          // rs below 18
        Assert.Equal(Rfc8188Exception.Format, await Code(bad));
        Assert.Equal(Rfc8188Exception.Format, (await Assert.ThrowsAsync<Rfc8188Exception>(() => DecryptAsync(v, ikm, 20))).Kind);
    }

    [Fact]
    public async Task A_full_last_record_followed_by_more_data_is_refused()
    {
        var ikm = new byte[32];
        // 8 bytes of data make a full last record at rs 25 (data, 0x02, tag); a copy of it after it is data after the last record
        var one = Rfc8188.Encrypt(ikm, new byte[16], 25, [], new byte[8]);
        Assert.Equal(21 + 25, one.Length);
        var more = one.Concat(one.Skip(21)).ToArray();
        Assert.Equal(Rfc8188Exception.Corrupt, (await Assert.ThrowsAsync<Rfc8188Exception>(() => DecryptAsync(more, ikm))).Kind);
    }

    [Fact]
    public async Task Nothing_is_handed_out_before_its_record_checked_and_the_limit_of_records_is_refused()
    {
        var ikm = new byte[32];
        var data = new byte[100];
        Random.Shared.NextBytes(data);
        var enc = Rfc8188.Encrypt(ikm, new byte[16], 40, [], data);       // records of 23 bytes of data
        var flipped = (byte[])enc.Clone();
        flipped[21 + 40 + 5] ^= 1;                                          // the second record
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<Rfc8188Exception>(() => Rfc8188.DecryptAsync(new MemoryStream(flipped), output, ikm, 1 << 20, CancellationToken.None));
        Assert.Equal(23, output.Length);                                    // only the checked first record
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Rfc8188.EncryptAsync(new MemoryStream(new byte[100]), new MemoryStream(), ikm, new byte[16], 40, ReadOnlyMemory<byte>.Empty, CancellationToken.None, 0, uint.MaxValue - 2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(45)]
    [InlineData(46)]
    [InlineData(47)]
    [InlineData(1000)]
    public async Task Any_length_round_trips_with_small_records(int length)
    {
        var ikm = new byte[32];
        var data = new byte[length];
        Random.Shared.NextBytes(data);
        using var enc = new MemoryStream();
        await Rfc8188.EncryptAsync(new MemoryStream(data), enc, ikm, new byte[16], 40, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.Equal(enc.ToArray(), Rfc8188.Encrypt(ikm, new byte[16], 40, [], data));   // memory and stream give the same bytes
        Assert.Equal(data, await DecryptAsync(enc.ToArray(), ikm));
    }
}
