using Base.Core;
using Caddy.Dns;

namespace Caddy.Tests;

/// <summary>The rules of record changes (TEST-01): pure, without a provider. A wrong record takes a site off the net, so every refusal is pinned here.</summary>
public class DnsRuleTests
{
    private static DnsRecord R(string id, string name, string type, string dest, int? prio = null) => new(id, name, type, prio, dest);
    private static readonly DnsRecord[] Zone =
    [
        R("1", "@", "A", "192.0.2.10"), R("2", "app", "A", "192.0.2.20"), R("3", "www", "CNAME", "example.com."), R("4", "@", "TXT", "v=spf1 -all"),
        R("5", "@", "MX", "mail.example.com", 10), R("6", "_acme-challenge", "TXT", "token"),
    ];
    /// <summary>The zone as it would be after the operations (the plan's zone).</summary>
    private static Result<DnsRecord[]> Apply(IReadOnlyList<DnsRecord> zone, IReadOnlyList<RecordOp> ops, ISet<string>? owned = null)
    {
        var p = DnsRules.Plan(zone, ops, owned);
        if (!p.Ok) return p.Error!;
        Result<DnsRecord[]> done = p.Value.Zone;
        return done;
    }

    private static Result<DnsRecord[]> Do(params RecordOp[] ops) => Apply(Zone, ops);
    private static RecordOp Create(DnsRecord r) => new(RecordOpKind.Create, null, r);
    private static RecordOp Change(string id, DnsRecord after) => new(RecordOpKind.Update, Zone.First(z => z.Id == id), after);
    private static RecordOp Delete(string id) => new(RecordOpKind.Delete, Zone.First(z => z.Id == id), null);
    private static string? Code(Result<DnsRecord[]> r) => r.Ok ? null : r.Error!.Fields!.Values.First();

    [Fact]
    public void A_record_is_created_changed_and_deleted()
    {
        var r = Do(Create(R("", "blog", "A", "192.0.2.30")), Change("2", R("2", "app", "A", "192.0.2.21")), Delete("4"));
        Assert.True(r.Ok);
        Assert.Contains(r.Value, x => x.Name == "blog" && x.Destination == "192.0.2.30");
        Assert.Contains(r.Value, x => x.Id == "2" && x.Destination == "192.0.2.21");
        Assert.DoesNotContain(r.Value, x => x.Id == "4");
        Assert.Equal(Zone.Length, r.Value.Length);
    }

    [Theory]
    [InlineData("A", "not-an-ip", "dns.not_ipv4")] [InlineData("A", "2001:db8::1", "dns.not_ipv4")] [InlineData("A", "192.0.2", "dns.not_ipv4")] [InlineData("A", "192.0.2.300", "dns.not_ipv4")]
    [InlineData("AAAA", "192.0.2.1", "dns.not_ipv6")] [InlineData("AAAA", "nope", "dns.not_ipv6")]
    [InlineData("TXT", "", "required")] [InlineData("CNAME", "a b", "invalid")]
    public void A_record_with_a_wrong_value_is_refused(string type, string dest, string code) => Assert.Equal(code, Code(Do(Create(R("", "x", type, dest)))));

    [Fact]
    public void A_txt_is_one_string_of_at_most_255_characters_without_control_characters()
    {
        Assert.True(Do(Create(R("", "t", "TXT", new string('a', 255)))).Ok);
        Assert.Equal("dns.txt_too_long", Code(Do(Create(R("", "t", "TXT", new string('a', 256))))));
        Assert.Equal("invalid", Code(Do(Create(R("", "t", "TXT", "a\nb")))));
    }

    [Theory]
    [InlineData("")] [InlineData("a b")] [InlineData("-a")] [InlineData("a..b")] [InlineData("a*")] [InlineData("a.*")] [InlineData("a/b")] [InlineData("{env.X}")]
    public void A_name_that_is_not_a_name_of_the_zone_is_refused(string name) => Assert.Equal("invalid", Code(Do(Create(R("", name, "A", "192.0.2.1")))));

    [Theory]
    [InlineData("@")] [InlineData("app")] [InlineData("*")] [InlineData("*.os")] [InlineData("a.b")] [InlineData("_dmarc")]
    public void A_name_of_the_zone_is_accepted(string name) => Assert.True(Do(Create(R("", name, "A", "192.0.2.1"))).Ok);

    [Fact]
    public void A_cname_is_alone_on_its_name_and_never_at_the_apex()
    {
        Assert.Equal("dns.cname_at_apex", Code(Do(Create(R("", "@", "CNAME", "other.example.net")))));
        Assert.Equal("dns.cname_exclusive", Code(Do(Create(R("", "www", "A", "192.0.2.5")))));          // next to the CNAME of www
        Assert.Equal("dns.cname_exclusive", Code(Do(Create(R("", "app", "CNAME", "other.example.net")))));   // next to the A of app
        Assert.Equal("dns.cname_exclusive", Code(Do(Create(R("", "www", "CNAME", "other.example.net")))));   // two CNAMEs
        Assert.True(Do(Delete("2"), Create(R("", "app", "CNAME", "other.example.net"))).Ok);                // the A goes, the CNAME comes: fine
    }

    [Fact]
    public void A_duplicate_is_refused_but_the_same_name_with_another_value_is_fine()
    {
        Assert.Equal("dns.duplicate", Code(Do(Create(R("", "app", "A", "192.0.2.20")))));
        Assert.True(Do(Create(R("", "app", "A", "192.0.2.21"))).Ok);
    }

    [Fact]
    public void Only_a_a_aaaa_cname_and_txt_are_edited_and_the_modules_challenge_records_are_untouchable()
    {
        Assert.Equal("dns.type_readonly", Code(Do(Delete("5"))));                                   // MX is read-only
        Assert.Equal("dns.type_readonly", Code(Do(Create(R("", "x", "MX", "mail.example.com", 10)))));
        Assert.Equal("dns.reserved", Code(Do(Delete("6"))));
        Assert.Equal("dns.reserved", Code(Do(Create(R("", "_acme-challenge", "TXT", "x")))));
        Assert.Equal("dns.reserved", Code(Do(Create(R("", "_acme-challenge.app", "TXT", "x")))));
        Assert.Equal("dns.reserved", Code(Do(Create(R("", "_acme-challenge.os", "TXT", "x")))));   // below an extra wildcard label (*.os.example.com)
        Assert.True(DnsRules.IsHidden(R("9", "_acme-challenge.os", "TXT", "x")));
        Assert.True(DnsRules.IsHidden(Zone[5])); Assert.False(DnsRules.IsHidden(Zone[0]));
    }

    [Fact]
    public void A_record_that_changed_at_the_provider_since_the_preview_is_not_overwritten()
    {
        var stale = new RecordOp(RecordOpKind.Update, R("2", "app", "A", "192.0.2.99"), R("2", "app", "A", "192.0.2.21"));
        Assert.Equal("dns.changed_elsewhere", Code(Do(stale)));
        Assert.Equal("dns.changed_elsewhere", Code(Do(new RecordOp(RecordOpKind.Delete, R("77", "x", "A", "192.0.2.1"), null))));   // it is gone
    }

    [Fact]
    public void A_record_that_a_ddns_job_keeps_cannot_be_changed_or_made_by_hand()
    {
        var owned = new HashSet<string> { "app|A" };
        Assert.Equal("dns.owned_by_job", Apply(Zone, [Change("2", R("2", "app", "A", "192.0.2.21"))], owned).Error!.Fields!.Values.First());
        Assert.False(Apply(Zone, [Delete("2")], owned).Ok);
        Assert.False(Apply(Zone, [Create(R("", "app", "A", "192.0.2.77"))], owned).Ok);
        Assert.True(Apply(Zone, [Create(R("", "app", "AAAA", "2001:db8::1"))], owned).Ok);   // another type is not the job's
    }

    [Fact]
    public void An_empty_or_huge_change_set_and_every_wrong_field_at_once()
    {
        Assert.False(Do().Ok);
        Assert.False(Apply(Zone, Enumerable.Range(0, 51).Select(i => Create(R("", "n" + i, "A", "192.0.2.1"))).ToArray()).Ok);
        var many = Do(Create(R("", "a b", "A", "x")), Create(R("", "ok", "A", "y")));
        Assert.True(many.Error!.Fields!.Count >= 3);
    }

    [Fact]
    public void The_digest_changes_with_any_change_and_the_content_compare_ignores_ids()
    {
        var d = DnsRules.Digest(Zone);
        Assert.Equal(d, DnsRules.Digest(Zone.Reverse()));
        Assert.NotEqual(d, DnsRules.Digest(Zone.Take(4)));
        Assert.Equal(d, DnsRules.Digest(Zone.Take(5)));          // a certificate challenge record appearing between preview and apply is no change
        Assert.NotEqual(d, DnsRules.Digest([.. Zone.Take(1), R("2", "app", "A", "192.0.2.21"), .. Zone.Skip(2)]));
        Assert.True(DnsRules.SameContent(Zone, Zone.Select(z => z with { Id = "x" + z.Id })));
        Assert.False(DnsRules.SameContent(Zone, Zone.Take(4)));
        Assert.True(DnsRules.SameContent(Zone, Zone.Take(5)));   // the module's challenge record is not part of what is compared
    }

    [Fact]
    public void A_change_is_described_in_plain_words()
    {
        var c = DnsRules.Describe([Create(R("", "blog", "A", "192.0.2.30")), Change("2", R("2", "app", "A", "192.0.2.21")), Delete("4")]);
        Assert.Equal(["dns.created", "dns.changed", "dns.deleted"], c.Select(x => x.Code).ToArray());
        Assert.Equal(("192.0.2.20", "192.0.2.21"), (c[1].Before, c[1].After));
    }

    [Fact]
    public void An_undo_is_the_reverse_change_set_and_goes_through_the_same_rules()
    {
        var ops = new[] { Create(R("", "blog", "A", "192.0.2.30")), Change("2", R("2", "app", "A", "192.0.2.21")), Delete("4") };
        var after = Do(ops).Value;
        var withIds = after.Select((z, i) => z.Id is null ? z with { Id = "n" + i } : z).ToArray();   // the provider gives the new record its id
        var undo = DnsRules.Reverse(ops, withIds);
        Assert.Equal(3, undo.Count);
        var back = Apply(withIds, undo);
        Assert.True(back.Ok);
        Assert.True(DnsRules.SameContent(Zone, back.Value));
    }

    [Fact]
    public void An_update_changes_the_destination_only_a_new_name_or_type_is_refused_and_sends_the_live_record()
    {
        Assert.Equal("dns.update_changes_name", Code(Do(Change("2", R("2", "other", "A", "192.0.2.20")))));
        Assert.Equal("dns.update_changes_name", Code(Do(Change("1", R("1", "@", "TXT", "x")))));
        var p = DnsRules.Plan(Zone, [Change("2", R("77", "APP", "A", "192.0.2.21", 9))]);
        Assert.True(p.Ok);
        Assert.Equal(("2", "app", null, "192.0.2.21"), (p.Value.Ops[0].After!.Id, p.Value.Ops[0].After!.Name, p.Value.Ops[0].After!.Priority, p.Value.Ops[0].After!.Destination));
        // as delete and create it is two operations, and a create never carries the request's id
        var two = DnsRules.Plan(Zone, [Delete("2"), Create(R("5", "other", "A", "192.0.2.20", 3))]);
        Assert.True(two.Ok); Assert.Null(two.Value.Ops[1].After!.Id); Assert.Null(two.Value.Ops[1].After!.Priority); Assert.Equal("2", two.Value.Ops[0].Before!.Id);
    }

    [Fact]
    public void The_reverse_of_an_update_only_touches_the_record_that_is_still_the_same_one()
    {
        var ops = new[] { Change("2", R("2", "app", "A", "192.0.2.21")) };
        var live = Zone.Select(z => z.Id == "2" ? z with { Destination = "192.0.2.21" } : z).ToArray();
        Assert.Single(DnsRules.Reverse(ops, live));
        // the same id, but the provider's record is another name or type now: nothing is reversed
        Assert.Empty(DnsRules.Reverse(ops, live.Select(z => z.Id == "2" ? z with { Name = "other" } : z).ToArray()));
        Assert.Empty(DnsRules.Reverse(ops, live.Select(z => z.Id == "2" ? z with { Type = "TXT" } : z).ToArray()));
    }

    [Theory]
    [InlineData("app\n")] [InlineData("a\nb")] [InlineData("app ")]
    public void A_name_with_a_newline_at_its_end_is_not_a_name(string name) => Assert.False(DnsRules.IsName(name));

    [Theory]
    [InlineData("203.0.113.5", true)] [InlineData("203.0.113.05", false)] [InlineData("203.0.113.5\n", false)] [InlineData("0x7f.0.0.1", false)] [InlineData(" 203.0.113.5", false)]
    public void An_ipv4_destination_is_accepted_only_in_its_canonical_text(string text, bool ok) => Assert.Equal(ok, DnsRules.IsIPv4(text));

    [Theory]
    [InlineData("2001:db8::1", true)] [InlineData("2001:0db8::1", false)] [InlineData("2001:DB8::1", false)] [InlineData("fe80::1%eth0", false)] [InlineData("::ffff:1.2.3.4", false)]
    public void An_ipv6_destination_is_accepted_only_in_its_canonical_text_without_a_zone(string text, bool ok) => Assert.Equal(ok, DnsRules.IsIPv6(text));

    [Fact]
    public void One_record_cannot_be_touched_twice_in_one_change_set_and_the_reverse_of_a_create_finds_the_provider_id()
    {
        Assert.Equal("dns.duplicate_op", Code(Do(Change("2", R("2", "app", "A", "192.0.2.21")), Delete("2"))));
        Assert.Equal("dns.duplicate_op", Code(Do(Change("2", R("2", "app", "A", "192.0.2.21")), Change("2", R("2", "app", "A", "192.0.2.22")))));
        // two records with the same content: the reverse takes the one the provider named, not the first
        var twin = new[] { R("20", "blog", "A", "192.0.2.30"), R("21", "blog", "A", "192.0.2.30") };
        var created = new[] { Create(R("21", "blog", "A", "192.0.2.30")) };
        Assert.Equal("21", DnsRules.Reverse(created, twin).Single().Before!.Id);
    }
}
