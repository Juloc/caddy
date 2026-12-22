// the old string calls are the reference here on purpose (UI layer step 5)
using Base.Ui;

namespace Base.Tests;

/// <summary>Badge, Notice and Button made with a name write exactly the HTML the old string call wrote (UI layer step 5).</summary>
public class NamedVariantTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts([("t.a", "Active")]));

    public static TheoryData<string, string> BadgeKinds => new()
    {
        { "", "Neutral" }, { "tertiary", "Neutral" }, { "ok", "Ok" }, { "accent", "Wait" }, { "wait", "Wait" }, { "warn", "Gone" }, { "gone", "Gone" },
        { "danger", "Danger" }, { "no", "No" }, { "fail", "Fail" }, { "info", "Info" },
    };

    private static Badge Named(string name, string key) => name switch
    {
        "Neutral" => Badge.Neutral(key), "Ok" => Badge.Ok(key), "Wait" => Badge.Wait(key), "Gone" => Badge.Gone(key), "Danger" => Badge.Danger(key),
        "No" => Badge.No(key), "Fail" => Badge.Fail(key), "Info" => Badge.Info(key), _ => throw new ArgumentException(name),
    };

    [Theory, MemberData(nameof(BadgeKinds))]
    public void A_named_badge_writes_what_the_string_kind_wrote(string old, string name)
    {
        Assert.Equal(Render(new Badge("t.a", old)), Render(Named(name, "t.a")));
        Assert.Equal(Render(new Badge("t.a", old) { Fixed = true, IconName = Ic.Key }), Render(new Badge("t.a", Enum.Parse<BadgeKind>(name)) { Fixed = true, IconName = Ic.Key }));
        Assert.Equal(Render(new Badge("t.a", old)), HtmlWriterTests.Render((ref Html h) => Badge.Write(ref h, "t.a", Enum.Parse<BadgeKind>(name)), HtmlWriterTests.Texts([("t.a", "Active")])));
    }

    [Fact]
    public void A_category_badge_writes_the_category_class_and_an_unknown_name_throws()
    {
        Assert.Equal(Render(new Badge("t.a", "cat-3")), Render(Badge.Category("t.a", "cat-3")));
        Assert.Contains("badge cat-3", Render(Badge.Category("t.a", "cat-3")));
        Assert.Throws<ArgumentException>(() => Badge.Category("t.a", "cat-10"));
        Assert.Throws<ArgumentException>(() => Badge.Category("t.a", "ok"));
    }

    [Theory]
    [InlineData("", "Info")]
    [InlineData("info", "Info")]
    [InlineData("ok", "Ok")]
    [InlineData("warn", "Warn")]
    [InlineData("danger", "Danger")]
    public void A_named_notice_writes_what_the_string_kind_wrote(string old, string name)
    {
        var kind = Enum.Parse<NoticeKind>(name);
        var content = new IComponent[] { new T("t.a"), new Text(" <b>") };
        var expected = Render(new Notice(old, content));
        Assert.Equal(expected, Render(new Notice(kind, content)));
        Assert.Equal(expected, Render(name switch { "Info" => Notice.Info(content), "Ok" => Notice.Ok(content), "Warn" => Notice.Warn(content), _ => Notice.Danger(content) }));
        Assert.Equal(Render(new Notice(old, new T("t.a"))), Render(name switch { "Info" => Notice.Info("t.a"), "Ok" => Notice.Ok("t.a"), "Warn" => Notice.Warn("t.a"), _ => Notice.Danger("t.a") }));
        Assert.Equal(Render(new Notice(old, new T("t.a")) { IconName = Ic.Shield }), Render(new Notice(kind, new T("t.a")) { IconName = Ic.Shield }));
    }

    [Fact]
    public void A_named_button_writes_what_the_old_call_wrote()
    {
        Assert.Equal(Render(new Button("t.a")), Render(Button.Primary("t.a")));
        Assert.Equal(Render(new Button("t.a", primary: false)), Render(Button.Tonal("t.a")));
        Assert.Equal(Render(new Button("t.a", true) { IconName = Ic.Check }), Render(Button.Primary("t.a", Ic.Check)));
        foreach (var (named, kind) in new (Func<string, string?, Button>, ButtonKind)[]
        {
            (Button.Primary, ButtonKind.Primary), (Button.Tonal, ButtonKind.Tonal), (Button.Quiet, ButtonKind.Quiet), (Button.Danger, ButtonKind.Danger),
            (Button.QuietDanger, ButtonKind.QuietDanger), (Button.Outline, ButtonKind.Outline), (Button.Neutral, ButtonKind.Neutral),
        })
        {
            Assert.Equal(Render(new Button("t.a", kind)), Render(named("t.a", null)));
            Assert.Equal(Render(new Button("t.a", kind) { IconName = Ic.Plus }), Render(named("t.a", Ic.Plus)));
        }
    }
}
