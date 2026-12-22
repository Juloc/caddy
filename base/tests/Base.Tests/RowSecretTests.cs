using Base.Accounts;

namespace Base.Tests;

/// <summary>A secret sealed for a table and a row opens only there (decision 582): pure, no database.</summary>
public class RowSecretTests
{
    private static readonly Guid RowA = new("6a756c6f-7300-4000-8000-000000000001"), RowB = new("6a756c6f-7300-4000-8000-000000000002");

    private static RowSecret Make(string? key = null) => new(new SecretBox(key ?? TestKeys.Key));

    [Fact]
    public void A_sealed_value_opens_in_its_own_row_and_is_not_the_plain_text()
    {
        var secret = Make();
        var sealedText = secret.Seal("mail_accounts", RowA, "app-password-value");
        Assert.DoesNotContain("app-password-value", sealedText);
        Assert.Equal("app-password-value", secret.Open("mail_accounts", RowA, sealedText));
        Assert.Equal("", secret.Open("mail_accounts", RowA, secret.Seal("mail_accounts", RowA, "")));
        Assert.NotEqual(sealedText, secret.Seal("mail_accounts", RowA, "app-password-value"));        // a fresh nonce each time
    }

    [Fact]
    public void A_value_copied_to_another_row_or_another_table_does_not_open()
    {
        var secret = Make();
        var sealedText = secret.Seal("mail_accounts", RowA, "app-password-value");
        Assert.Null(secret.Open("mail_accounts", RowB, sealedText));                      // another row
        Assert.Null(secret.Open("calendar_accounts", RowA, sealedText));                  // another table
        Assert.Null(secret.Open("Mail_Accounts", RowA, sealedText));                      // the name counts exactly
        Assert.Null(secret.Open("mail_accounts.token", RowA, sealedText));                // another column named in the table
        Assert.Equal("app-password-value", secret.Open("mail_accounts", RowA, sealedText));
    }

    [Fact]
    public void A_tampered_cut_foreign_or_empty_value_gives_null_and_never_throws()
    {
        var secret = Make();
        var bytes = Convert.FromBase64String(secret.Seal("t", RowA, "value"));
        foreach (var at in new[] { 0, 12, 20, bytes.Length - 1 })                          // the nonce, the tag and the cipher text
        {
            var copy = (byte[])bytes.Clone();
            copy[at] ^= 1;
            Assert.Null(secret.Open("t", RowA, Convert.ToBase64String(copy)));
        }
        Assert.Null(secret.Open("t", RowA, Convert.ToBase64String(bytes[..^1])));          // cut
        Assert.Null(secret.Open("t", RowA, Convert.ToBase64String(bytes[..10])));          // shorter than a nonce and a tag
        Assert.Null(secret.Open("t", RowA, "not base64 !!"));
        Assert.Null(secret.Open("t", RowA, ""));
        Assert.Null(secret.Open("t", RowA, null));
        Assert.Null(Make(Convert.ToBase64String(new byte[32])).Open("t", RowA, Convert.ToBase64String(bytes)));   // another key
    }

    [Fact]
    public void A_table_must_be_named()
    {
        var secret = Make();
        Assert.Throws<ArgumentException>(() => secret.Seal("", RowA, "x"));
        Assert.Throws<ArgumentException>(() => secret.Open(" ", RowA, "x"));
        Assert.Throws<ArgumentNullException>(() => secret.Seal("t", RowA, null!));
    }

    [Fact]
    public void The_text_round_trip_of_the_box_opens_its_own_value_and_gives_null_for_anything_else()
    {
        var box = new SecretBox(TestKeys.Key);
        var text = box.SealText("value", RowA);
        Assert.Equal("value", box.OpenText(text, RowA));
        Assert.Equal("", box.OpenText(box.SealText("", RowA), RowA));
        Assert.Null(box.OpenText(text, RowB));                          // another owner
        Assert.Null(box.OpenText("not base64 !!", RowA));
        Assert.Null(box.OpenText("", RowA));
        Assert.Null(box.OpenText(null, RowA));
        Assert.Null(box.OpenText(Convert.ToBase64String(new byte[5]), RowA));        // too short to be a sealed value
        Assert.Null(new SecretBox(Convert.ToBase64String(new byte[32])).OpenText(text, RowA));
    }
}
