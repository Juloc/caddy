using Base.Ui;

namespace Base.Tests;

/// <summary>KIT-06: a tag, badge or chip starts with a collapsible space, so it never sits glued to the word before it ("NameNew").</summary>
public class GapTests
{

    [Fact]
    public void Badge_write_starts_with_a_space() =>
        Assert.StartsWith(" <span class=\"badge", HtmlWriterTests.Render((ref Html h) => Badge.Write(ref h, "t.new", BadgeKind.Ok), HtmlWriterTests.Texts(("t.new", "New"))));

    [Fact]
    public void StateTag_write_starts_with_a_space() =>
        Assert.StartsWith(" <span class=\"badge", HtmlWriterTests.Render((ref Html h) => StateTag.Write(ref h, "ok", "state.ok"), HtmlWriterTests.Texts(("state.ok", "Active"))));

    [Fact]
    public void Gap_is_one_plain_space() =>
        Assert.Equal(" ", HtmlWriterTests.Render((ref Html h) => h.Gap(), HtmlWriterTests.Texts()));
}
