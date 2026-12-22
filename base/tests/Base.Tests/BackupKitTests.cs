using System.Security.Cryptography;
using System.Text;
using Base.Web.Backup;

namespace Base.Tests;

/// <summary>The shared parts of an encrypted backup (decision 792): recovery key, encrypted file, target, retention.</summary>
public class BackupKitTests
{
    private static readonly KeyWrapFormat JulOs = new("JULOS-KEY-WRAP 1", "julos-key-wrap-v1");
    private static readonly byte[] Master = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    // ---- recovery key ----

    [Fact]
    public void The_recovery_key_is_52_characters_in_groups_of_four_and_reads_back_with_slips_of_spacing()
    {
        var key = RecoveryKey.New();
        var text = RecoveryKey.Format(key);
        Assert.Matches(@"^[A-Z2-7]{4}(-[A-Z2-7]{4}){12}$", text);
        Assert.Equal(key, RecoveryKey.Parse(text));
        Assert.Equal(key, RecoveryKey.Parse("  " + text.ToLowerInvariant().Replace('-', ' ') + "\n"));
        Assert.Null(RecoveryKey.Parse(text[..^5]));
        Assert.Null(RecoveryKey.Parse("not a key"));
        Assert.Null(RecoveryKey.Parse(null));
    }

    [Fact]
    public void The_wrapped_key_opens_with_its_recovery_key_only_and_survives_the_file_form()
    {
        var secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var recovery = RecoveryKey.New();
        var wrapped = RecoveryKey.Wrap(secret, recovery, JulOs);
        Assert.NotEqual(wrapped, RecoveryKey.Wrap(secret, recovery, JulOs));
        Assert.Equal(secret, RecoveryKey.Unwrap(wrapped, recovery, JulOs));
        Assert.Null(RecoveryKey.Unwrap(wrapped, RecoveryKey.New(), JulOs));
        var flipped = (byte[])wrapped.Clone();
        flipped[^1] ^= 1;
        Assert.Null(RecoveryKey.Unwrap(flipped, recovery, JulOs));
        Assert.Equal(wrapped, RecoveryKey.FromFile(RecoveryKey.ToFile(wrapped, JulOs), JulOs));
        Assert.Null(RecoveryKey.FromFile(Encoding.ASCII.GetBytes("something else\nAAAA\n"), JulOs));
        Assert.DoesNotContain(Convert.ToBase64String(secret), Encoding.ASCII.GetString(RecoveryKey.ToFile(wrapped, JulOs)));
    }

    [Fact]
    public void The_JulOS_format_is_read_and_written_as_JulOS_has_always_done_and_another_format_does_not_mix()
    {
        var secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var recovery = RecoveryKey.New();
        // a file as the old JulOS code wrote it: nonce (12), tag (16), cipher text; key = HKDF-SHA256(recovery key, no salt, info), the info is also the associated data
        var info = Encoding.ASCII.GetBytes("julos-key-wrap-v1");
        var old = new byte[12 + 16 + secret.Length];
        RandomNumberGenerator.Fill(old.AsSpan(0, 12));
        using (var aes = new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, recovery, 32, info: info), 16))
            aes.Encrypt(old.AsSpan(0, 12), secret, old.AsSpan(28), old.AsSpan(12, 16), info);
        Assert.Equal(secret, RecoveryKey.Unwrap(old, recovery, JulOs));
        var file = RecoveryKey.ToFile(RecoveryKey.Wrap(secret, recovery, JulOs), JulOs);
        Assert.StartsWith("JULOS-KEY-WRAP 1\n", Encoding.ASCII.GetString(file));
        Assert.Equal(secret, RecoveryKey.Unwrap(RecoveryKey.FromFile(file, JulOs)!, recovery, JulOs));
        var other = new KeyWrapFormat("EXAMPLE-KEY-WRAP 1", "example-key-wrap-v1");
        Assert.Null(RecoveryKey.FromFile(file, other));
        Assert.Null(RecoveryKey.Unwrap(old, recovery, other));
    }

    // ---- encrypted stream ----

    private static async Task<byte[]> EncryptAsync(byte[] data, byte[]? key = null)
    {
        using var output = new MemoryStream();
        await EncryptedStream.EncryptAsync(new MemoryStream(data), output, key ?? Master, CancellationToken.None);
        return output.ToArray();
    }

    private static async Task<byte[]> DecryptAsync(byte[] data, byte[]? key = null)
    {
        using var output = new MemoryStream();
        await EncryptedStream.DecryptAsync(new MemoryStream(data), output, key ?? Master, CancellationToken.None);
        return output.ToArray();
    }

    private static async Task<string> CodeOf(byte[] data, byte[]? key = null) =>
        (await Assert.ThrowsAsync<BackupException>(() => DecryptAsync(data, key))).Code;

    private const int Data = EncryptedStream.RecordSize - 17;   // plain bytes of a full record

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(Data - 1)]
    [InlineData(Data)]
    [InlineData(Data + 1)]
    [InlineData(3 * Data + 5)]
    [InlineData(5_000_000)]
    public async Task A_file_round_trips(int length)
    {
        var data = RandomNumberGenerator.GetBytes(length);
        var encrypted = await EncryptAsync(data);
        Assert.Equal(data, await DecryptAsync(encrypted));
        Assert.Equal(21 + length + 17 * Math.Max(1, (length + Data - 1) / Data), encrypted.Length);    // header 21 (no key id), one delimiter and tag per record
    }

    [Fact]
    public async Task Two_encryptions_of_the_same_input_differ_and_the_format_is_pinned_by_a_vector()
    {
        var data = "hello"u8.ToArray();
        Assert.NotEqual(await EncryptAsync(data), await EncryptAsync(data));
        var salt = Enumerable.Range(0x20, 16).Select(i => (byte)i).ToArray();
        using var output = new MemoryStream();
        await EncryptedStream.EncryptAsync(new MemoryStream(data), output, Master, salt, 0, CancellationToken.None);
        // RFC 8188 header (salt, rs = 65536, idlen 0) and one record; the construction itself is proven by the RFC's vectors in Rfc8188Tests
        Assert.Equal("202122232425262728292A2B2C2D2E2F0001000000" + "23B55378B2756529542A3B3BA86981FDCC164796C6B3", Convert.ToHexString(output.ToArray()));
        Assert.Equal(data, await DecryptAsync(output.ToArray()));
    }

    [Fact]
    public async Task Tampering_is_refused_with_a_stable_code()
    {
        var data = RandomNumberGenerator.GetBytes(3 * Data + 100);
        var e = await EncryptAsync(data);
        var rec = EncryptedStream.RecordSize;
        Assert.Equal(BackupException.Truncated, await CodeOf(e[..(21 + 3 * rec)]));            // the last record dropped
        Assert.Equal(BackupException.Corrupt, await CodeOf(e[..(e.Length - 5)]));               // cut inside the last record: its tag fails
        Assert.Equal(BackupException.Corrupt, await CodeOf([.. e, 0]));                         // data after the last record
        var flipped = (byte[])e.Clone();
        flipped[21 + 10] ^= 1;
        Assert.Equal(BackupException.Corrupt, await CodeOf(flipped));
        var swapped = e[..21].Concat(e[(21 + rec)..(21 + 2 * rec)]).Concat(e[21..(21 + rec)]).Concat(e[(21 + 2 * rec)..]).ToArray();
        Assert.Equal(BackupException.Corrupt, await CodeOf(swapped));
        var duplicated = e[..(21 + rec)].Concat(e[21..(21 + rec)]).Concat(e[(21 + rec)..]).ToArray();
        Assert.Equal(BackupException.Corrupt, await CodeOf(duplicated));
        Assert.Equal(BackupException.Corrupt, await CodeOf(e, RandomNumberGenerator.GetBytes(32)));   // the wrong master key
        var format = (byte[])e.Clone();
        format[17] = 0xFF;                                                                       // a record size above what this reader takes
        Assert.Equal(BackupException.Format, await CodeOf(format));
        Assert.Equal(BackupException.Truncated, await CodeOf([]));
    }

    [Fact]
    public async Task No_plain_text_comes_out_before_its_record_checked_and_a_bad_key_length_is_refused()
    {
        var e = await EncryptAsync(RandomNumberGenerator.GetBytes(2 * Data + 10));
        e[21 + EncryptedStream.RecordSize + 3] ^= 1;                                            // the second record
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<BackupException>(() => EncryptedStream.DecryptAsync(new MemoryStream(e), output, Master, CancellationToken.None));
        Assert.Equal(Data, output.Length);
        await Assert.ThrowsAsync<ArgumentException>(() => EncryptAsync([1], new byte[16]));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EncryptedStream.EncryptAsync(new MemoryStream(new byte[10]), new MemoryStream(), Master, new byte[16], uint.MaxValue, CancellationToken.None));
    }

    // ---- folder target ----

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "base-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task A_folder_target_puts_atomically_lists_reads_and_deletes_only_its_own_names()
    {
        var dir = TempDir();
        try
        {
            await using var target = new FolderTarget(dir, n => n.StartsWith("app-", StringComparison.Ordinal));
            await target.OpenAsync(CancellationToken.None);
            await target.PutAsync("app-1.enc", new MemoryStream("one"u8.ToArray()), CancellationToken.None);
            await target.PutAsync("app-1.enc", new MemoryStream("one!"u8.ToArray()), CancellationToken.None);   // replaced
            File.WriteAllText(Path.Combine(dir, "other.txt"), "not ours");
            File.WriteAllText(Path.Combine(dir, "app-2.enc.tmp"), "half");
            var list = await target.ListAsync(CancellationToken.None);
            var one = Assert.Single(list);
            Assert.Equal(("app-1.enc", 4), (one.Name, one.Bytes));
            Assert.True(DateTimeOffset.UtcNow - one.Time < TimeSpan.FromMinutes(5));
            Assert.Equal("one!"u8.ToArray(), await target.ReadAsync("app-1.enc", CancellationToken.None));
            Assert.Null(await target.ReadAsync("app-9.enc", CancellationToken.None));
            await using (var read = (await target.OpenReadAsync("app-1.enc", CancellationToken.None))!) Assert.Equal(4, read.Length);
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(dir, "app-1.enc")));
            Assert.False(File.Exists(Path.Combine(dir, "app-1.enc.tmp")));
            foreach (var bad in new[] { "other.txt", "../app-1.enc", "app-/x", "app-1.enc.tmp", "" })
            {
                Assert.Equal("name", (await Assert.ThrowsAsync<BackupTargetException>(() => target.DeleteAsync(bad, CancellationToken.None))).Code);
                await Assert.ThrowsAsync<BackupTargetException>(() => target.PutAsync(bad, new MemoryStream(), CancellationToken.None));
            }
            await target.DeleteAsync("app-1.enc", CancellationToken.None);
            Assert.Empty(await target.ListAsync(CancellationToken.None));
            Assert.True(File.Exists(Path.Combine(dir, "other.txt")));
            Assert.Empty(Directory.GetFiles(dir, ".probe-*"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_folder_target_never_creates_its_root()
    {
        var missing = Path.Combine(Path.GetTempPath(), "base-backup-missing-" + Guid.NewGuid().ToString("N"));
        await using var target = new FolderTarget(missing);
        Assert.Equal("folder_missing", (await Assert.ThrowsAsync<BackupTargetException>(() => target.OpenAsync(CancellationToken.None))).Code);
        Assert.DoesNotContain(missing, (await Assert.ThrowsAsync<BackupTargetException>(() => target.PutAsync("a.enc", new MemoryStream([1]), CancellationToken.None))).Message);
        Assert.DoesNotContain(missing, (await Assert.ThrowsAsync<BackupTargetException>(() => target.ListAsync(CancellationToken.None))).Message);
        Assert.False(Directory.Exists(missing));
    }

    // ---- retention ----

    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static BackupSet Set(string name, int daysAgo, int hour = 3, BackupKind kind = BackupKind.Daily) =>
        new(name, new DateTimeOffset(Now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-daysAgo).AddHours(hour), kind);

    [Fact]
    public void Retention_keeps_the_newest_of_each_of_30_days_the_update_sets_and_the_newest_three()
    {
        var sets = new List<BackupSet>();
        for (var d = 0; d < 40; d++) sets.Add(Set($"d{d:00}", d));
        sets.Add(Set("d05-extra", 5, 2));                                   // a second daily set of a day
        sets.Add(Set("d05-update", 5, 1, BackupKind.Update));              // an update set of that day
        sets.Add(Set("d45-update", 45, 1, BackupKind.Update));             // too old
        var gone = BackupRetention.ToDelete(sets, Now);
        Assert.Equal(["d05-extra", "d30", "d31", "d32", "d33", "d34", "d35", "d36", "d37", "d38", "d39", "d45-update"], gone);
        Assert.DoesNotContain("d05-update", gone);
    }

    [Fact]
    public void Retention_never_deletes_the_newest_three_even_when_old_and_handles_nothing()
    {
        Assert.Empty(BackupRetention.ToDelete([], Now));
        var old = new[] { Set("a", 100), Set("b", 101), Set("c", 102), Set("d", 103), Set("e", 104) };
        Assert.Equal(["d", "e"], BackupRetention.ToDelete(old, Now));
        Assert.Empty(BackupRetention.ToDelete([Set("only", 400)], Now));
    }

    [Fact]
    public void Retention_days_are_UTC_days_a_future_set_is_kept_without_a_slot_and_equal_times_keep_one()
    {
        // 23:59 and 00:01 are two days; the newest of each stays, the older one of the same day goes
        var a = new BackupSet("late", new DateTimeOffset(2026, 12, 1, 23, 59, 0, TimeSpan.Zero));
        var b = new BackupSet("early", new DateTimeOffset(2026, 12, 2, 0, 1, 0, TimeSpan.Zero));
        var c = new BackupSet("early-older", new DateTimeOffset(2026, 12, 2, 0, 0, 30, TimeSpan.Zero));
        var fill = Enumerable.Range(1, 3).Select(i => Set("new" + i, i - 1, 11)).ToList();       // the newest three are other sets
        Assert.Equal(["early-older"], BackupRetention.ToDelete([a, b, c, .. fill], Now));
        // a time zone of the set does not move its day: 01:00 at +02:00 is 23:00 the day before in UTC
        var zoned = new BackupSet("zoned", new DateTimeOffset(2026, 12, 3, 1, 0, 0, TimeSpan.FromHours(2)));
        var other = new BackupSet("utc-day", new DateTimeOffset(2026, 12, 2, 22, 0, 0, TimeSpan.Zero));
        Assert.Equal(["utc-day"], BackupRetention.ToDelete([zoned, other, .. fill], Now));

        // a future set is kept, wins no day and takes no slot of the newest three
        var future = new BackupSet("future", Now.AddDays(2));
        var day = new[] { Set("x1", 10, 9), Set("x2", 10, 4) };
        Assert.Equal(["x2"], BackupRetention.ToDelete([future, .. day, .. fill], Now));
        Assert.Equal(["old4"], BackupRetention.ToDelete([future, Set("old1", 100), Set("old2", 101), Set("old3", 102), Set("old4", 103)], Now));

        // equal times: one stays (the later name), the other goes
        var t = Now.AddDays(-5);
        Assert.Equal(["same-a"], BackupRetention.ToDelete([new("same-a", t), new("same-b", t), .. fill], Now));
    }

    [Fact]
    public void Retention_policy_every_in_window_keeps_all_sets_of_the_window_and_the_edge_is_exactly_keep_days()
    {
        var fill = Enumerable.Range(1, 3).Select(i => Set("new" + i, 0, 10 + i)).ToList();
        var policy = new RetentionPolicy(KeepDays: 10, NewestKept: 3, EveryInWindow: true);
        var twoADay = new[] { Set("a1", 5, 9), Set("a2", 5, 4) };
        Assert.Empty(BackupRetention.ToDelete([.. twoADay, .. fill], Now, policy));
        Assert.Equal(["a2"], BackupRetention.ToDelete([.. twoADay, .. fill], Now, policy with { EveryInWindow = false }));
        var edge = new BackupSet("edge", Now.AddDays(-10));
        var past = new BackupSet("past", Now.AddDays(-10).AddSeconds(-1));
        Assert.Equal(["past"], BackupRetention.ToDelete([edge, past, .. fill], Now, policy));
    }

    [Fact]
    public void Retention_policy_newest_kept_keeps_sets_beyond_the_window()
    {
        var old = new[] { Set("a", 100), Set("b", 101), Set("c", 102), Set("d", 103), Set("e", 104) };
        Assert.Equal(["e"], BackupRetention.ToDelete(old, Now, new RetentionPolicy(NewestKept: 4)));
        Assert.Equal(["b", "c", "d", "e"], BackupRetention.ToDelete(old, Now, new RetentionPolicy(NewestKept: 1)));
        Assert.Empty(BackupRetention.ToDelete([Set("only", 400)], Now, new RetentionPolicy(KeepDays: 1, NewestKept: 1)));
        var future = new BackupSet("future", Now.AddDays(2));
        Assert.Equal(["b"], BackupRetention.ToDelete([future, old[0], old[1]], Now, new RetentionPolicy(NewestKept: 1)));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(-1, 3)]
    [InlineData(30, 0)]
    [InlineData(30, -5)]
    public void Retention_policy_with_a_bad_argument_throws(int days, int newest) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => BackupRetention.ToDelete([Set("a", 1)], Now, new RetentionPolicy(days, newest)));

    [Fact]
    public void Retention_old_call_and_the_default_policy_give_the_same_result()
    {
        var sets = new List<BackupSet>();
        for (var d = 0; d < 45; d++) { sets.Add(Set($"d{d:00}", d)); if (d % 4 == 0) sets.Add(Set($"x{d:00}", d, 1)); if (d % 7 == 0) sets.Add(Set($"u{d:00}", d, 2, BackupKind.Update)); }
        sets.Add(new BackupSet("future", Now.AddDays(3)));
        foreach (var n in new[] { 0, 1, 3, 20, 60 })
        {
            var sub = sets.Take(n);
            Assert.Equal(BackupRetention.ToDelete(sub, Now), BackupRetention.ToDelete(sub, Now, new RetentionPolicy()));
        }
        Assert.Equal(BackupRetention.ToDelete(sets, Now), BackupRetention.ToDelete(sets, Now, new RetentionPolicy(BackupRetention.KeepDays, BackupRetention.NewestKept)));
    }

    // ---- leftovers of a folder target ----

    [Fact]
    public async Task A_folder_target_cleans_only_its_own_old_tmp_files_and_never_follows_a_link()
    {
        var dir = TempDir();
        var outside = TempDir();
        try
        {
            await using var target = new FolderTarget(dir, n => n.StartsWith("app-", StringComparison.Ordinal));
            var old = DateTime.UtcNow.AddHours(-3);
            string P(string n) => Path.Combine(dir, n);
            foreach (var n in new[] { "app-old.enc.tmp", "app-fresh.enc.tmp", "other-old.enc.tmp", "app-old.txt", ".hidden.tmp", "app-keep.enc" }) File.WriteAllText(P(n), "x");
            foreach (var n in new[] { "app-old.enc.tmp", "other-old.enc.tmp", "app-old.txt", "app-keep.enc", ".hidden.tmp" }) File.SetLastWriteTimeUtc(P(n), old);
            var victim = Path.Combine(outside, "victim.txt");
            File.WriteAllText(victim, "keep me");
            File.SetLastWriteTimeUtc(victim, old);
            var linked = false;
            try { File.CreateSymbolicLink(P("app-link.enc.tmp"), victim); linked = true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }

            Assert.Equal(1, await target.CleanLeftoversAsync(TimeSpan.FromHours(1), CancellationToken.None));
            Assert.False(File.Exists(P("app-old.enc.tmp")));
            foreach (var n in new[] { "app-fresh.enc.tmp", "other-old.enc.tmp", "app-old.txt", "app-keep.enc", ".hidden.tmp" }) Assert.True(File.Exists(P(n)), n);
            Assert.Equal("keep me", File.ReadAllText(victim));
            if (linked) Assert.NotNull(new FileInfo(P("app-link.enc.tmp")).LinkTarget);
            // with no age at all every tmp of its own goes (the fresh one), the link still stays and its target is untouched
            Assert.Equal(1, await target.CleanLeftoversAsync(TimeSpan.Zero, CancellationToken.None));
            Assert.False(File.Exists(P("app-fresh.enc.tmp")));
            if (linked) Assert.NotNull(new FileInfo(P("app-link.enc.tmp")).LinkTarget);
            Assert.Equal("keep me", File.ReadAllText(victim));
            Assert.Equal(["app-keep.enc", "app-old.txt"], (await target.ListAsync(CancellationToken.None)).Select(f => f.Name).Order().ToArray());   // List stays without .tmp
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => target.CleanLeftoversAsync(TimeSpan.FromSeconds(-1), CancellationToken.None));

            await using var missing = new FolderTarget(Path.Combine(dir, "nope"));
            Assert.Equal("folder_missing", (await Assert.ThrowsAsync<BackupTargetException>(() => missing.CleanLeftoversAsync(TimeSpan.Zero, CancellationToken.None))).Code);
        }
        finally { Directory.Delete(dir, true); Directory.Delete(outside, true); }
    }

    // ---- the last record: data after it, and a short record that is not last ----

    private static readonly byte[] Salt16 = Enumerable.Range(0x40, 16).Select(i => (byte)i).ToArray();
    private static byte[] Plain(int dataLength, byte delimiter) => [.. new byte[dataLength], delimiter];
    private static readonly int Full = EncryptedStream.RecordSize - 16;     // plain bytes of a full record, with its delimiter

    private static Task<byte[]> Out(byte[] stream) => DecryptAsync(stream);

    [Fact]
    public async Task A_full_last_record_followed_by_a_byte_or_a_record_is_refused_and_a_short_record_with_delimiter_1_is_truncated()
    {
        var rs = (uint)EncryptedStream.RecordSize;
        // a full last record (delimiter 2) is valid on its own
        var good = Base.Accounts.Rfc8188.Build(Master, Salt16, rs, Plain(Full - 1, 2));
        Assert.Equal(Full - 1, (await Out(good)).Length);
        // plus one byte, and plus a whole extra record
        Assert.Equal(BackupException.Corrupt, await CodeOf([.. good, 7]));
        var extra = Base.Accounts.Rfc8188.Build(Master, Salt16, rs, Plain(Full - 1, 1), Plain(5, 2));      // a second record is a proper one...
        Assert.Equal(Full - 1 + 5, (await Out(extra)).Length);
        var twoLast = Base.Accounts.Rfc8188.Build(Master, Salt16, rs, Plain(Full - 1, 2), Plain(5, 2));    // ...but not after a last record
        Assert.Equal(BackupException.Corrupt, await CodeOf(twoLast));
        // a final record with delimiter 1 shorter than rs: the real last record is missing
        var short1 = Base.Accounts.Rfc8188.Build(Master, Salt16, rs, Plain(Full - 1, 1), Plain(5, 1));
        Assert.Equal(BackupException.Truncated, await CodeOf(short1));
    }

    // ---- decrypt to a file ----

    [Fact]
    public async Task Decrypting_to_a_file_renames_only_after_success_and_leaves_nothing_after_a_fault()
    {
        var dir = TempDir();
        try
        {
            var data = RandomNumberGenerator.GetBytes(3 * Data + 5);
            var e = await EncryptAsync(data);
            var dest = Path.Combine(dir, "out.bin");
            await EncryptedStream.DecryptToFileAsync(new MemoryStream(e), dest, Master, CancellationToken.None);
            Assert.Equal(data, await File.ReadAllBytesAsync(dest));
            Assert.Equal([dest], Directory.GetFiles(dir));
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(dest));

            var bad = (byte[])e.Clone();
            bad[^3] ^= 1;
            var dest2 = Path.Combine(dir, "bad.bin");
            await Assert.ThrowsAsync<BackupException>(() => EncryptedStream.DecryptToFileAsync(new MemoryStream(bad), dest2, Master, CancellationToken.None));
            Assert.False(File.Exists(dest2));
            Assert.Equal([dest], Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
