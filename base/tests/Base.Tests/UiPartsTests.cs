using Base.Core;
using Base.Service;
using Base.Ui;

namespace Base.Tests;

/// <summary>The parts of 1.0 step 3 that the door is made of: texts with numbers and words, the field options, the glyph, the notice, the steps, the language of a request.</summary>
public class UiPartsTests
{
    private static string Render(HtmlWriterTests.Write write, params (string Key, string Value)[] texts) => HtmlWriterTests.Render(write, HtmlWriterTests.Texts(texts));

    [Fact]
    public void A_text_may_hold_numbers_and_a_word_of_the_page()
    {
        var texts = new[] { ("a.steps", "Step {n} of {of}"), ("a.intro", "Account for {name} & friends") };
        Assert.Equal("<i>Step 2 of 3</i>", Render((ref Html h) => { h.Open(Tag.I); h.T("a.steps", ("n", 2), ("of", 3)); h.Close(Tag.I); }, texts));
        Assert.Equal("<i title=\"Step 1 of 2\"></i>", Render((ref Html h) => { h.Open(Tag.I); h.AttrT(Attr.Title, "a.steps", ("n", 1), ("of", 2)); h.Close(Tag.I); }, texts));
        // the word is encoded; the text around it was encoded once at start
        Assert.Equal("<i>Account for &lt;b&gt;Tom&lt;/b&gt; &amp; friends</i>", Render((ref Html h) => { h.Open(Tag.I); h.T("a.intro", "name", "<b>Tom</b>"); h.Close(Tag.I); }, texts));
        // a placeholder without a value is a mistake of the code, not a text that shows "{of}"
        Assert.Throws<KeyNotFoundException>(() => Render((ref Html h) => h.T("a.steps", ("n", 2)), texts));
    }

    [Fact]
    public void The_steps_mark_n_of_the_bars()
    {
        var html = Render((ref Html h) => new Steps(2, 3).Write(ref h), ("steps.label", "Step {n} of {of}"));
        Assert.Equal("<div class=\"steps\" role=\"img\" aria-label=\"Step 2 of 3\"><i class=\"on\"></i><i class=\"on\"></i><i></i></div>", html);
    }

    [Fact]
    public void A_danger_notice_is_announced_and_carries_its_icon()
    {
        var html = Render((ref Html h) => Notice.Danger(new Text("Sign-in <failed>")).Write(ref h));
        Assert.StartsWith("<div class=\"notice danger\" role=\"alert\"><svg class=\"icon\" aria-hidden=\"true\" focusable=\"false\"><use href=\"/a/test/icons.svg#alert\"></use></svg>", html);
        Assert.EndsWith("<div class=\"notice-text\">Sign-in &lt;failed&gt;</div></div>", html);
    }

    [Fact]
    public void A_glyph_takes_only_the_parts_and_attributes_of_a_drawing()
    {
        var html = Render((ref Html h) => new Glyph("""<path class="f" d="M1 1h2"/><circle cx="1" cy="2" r="3"/><rect x="1" y="2" width="3" height="4" rx="1"/>""").Write(ref h));
        Assert.Contains("<path class=\"f\" d=\"M1 1h2\"></path>", html);
        Assert.Contains("<circle cx=\"1\" cy=\"2\" r=\"3\"></circle>", html);
        Assert.Throws<ArgumentException>(() => new Glyph("""<path d="M1 1" onclick="x"/>"""));
        Assert.Throws<ArgumentException>(() => new Glyph("""<path d="M1 1" style="fill:red"/>"""));
        Assert.Throws<ArgumentException>(() => new Glyph("""<path d="M1 1" class="evil"/>"""));
        Assert.Throws<ArgumentException>(() => new Glyph("<script>alert(1)</script>"));
    }

    [Fact]
    public void A_field_can_hide_its_label_keep_a_value_out_of_the_page_and_ask_for_the_right_keyboard()
    {
        var form = new FormState(new FormData(new Microsoft.AspNetCore.Http.FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
            { ["user"] = "jul", ["password"] = "secret-typed", ["code"] = "123456" })), null);
        var texts = new[] { ("l.user", "User"), ("l.password", "Password"), ("l.code", "Code"), ("p.code", "Code (6 digits)") };
        var html = Render((ref Html h) =>
        {
            new FormControl("user", "l.user", form).LabelHidden().Hints("username").Raw().Required().Autofocus().Write(ref h);
            new FormControl("password", "l.password", form, ControlKind.Password).LabelHidden().NoEcho().Write(ref h);
            new FormControl("code", "l.code", form).LabelHidden("p.code").InputClass("code").Hints("one-time-code", "numeric").NoEcho().Write(ref h);
        }, texts);
        Assert.Contains("<label class=\"sr-only\" for=\"f-user\">User</label>", html);
        Assert.Contains("placeholder=\"User\"", html);
        Assert.Contains("placeholder=\"Code (6 digits)\"", html);
        Assert.Contains("value=\"jul\"", html);                                        // the name is kept
        Assert.DoesNotContain("secret-typed", html);                                  // the password and the code never come back
        Assert.DoesNotContain("123456", html);
        Assert.Contains("type=\"password\"", html);
        Assert.Contains("class=\"input code\"", html);
        Assert.Contains("inputmode=\"numeric\"", html);
        Assert.Contains("autocomplete=\"one-time-code\"", html);
        Assert.Contains("autocapitalize=\"none\" spellcheck=\"false\" required autofocus", html);
    }

    [Fact]
    public void A_request_reads_in_the_persons_language_else_the_browsers_else_german()
    {
        var de = HtmlWriterTests.Texts(("k", "Hallo"));
        var en = new TextSet("en", System.Collections.Frozen.FrozenDictionary<string, byte[]>.Empty);
        var catalog = new TextCatalog(new Dictionary<string, TextSet> { ["de"] = de, ["en"] = en });
        Assert.Equal("en", catalog.For("en", "de").Language);                                   // the person's own choice wins
        Assert.Equal("en", catalog.For("system", "en-US,en;q=0.9,de;q=0.8").Language);
        Assert.Equal("de", catalog.For("system", "de-AT,de;q=0.9").Language);
        Assert.Equal("en", catalog.For(null, "fr-FR,fr;q=0.9,en;q=0.8,de;q=0.7").Language);       // the best weight among the languages the app has
        Assert.Equal("de", catalog.For(null, "fr").Language);                                    // nothing the app has: German, the default
        Assert.Equal("de", catalog.For(null, null).Language);
        Assert.Equal("de", catalog.For(null, "en;q=0,de;q=0.1").Language);                        // q=0 means not wanted
        Assert.Equal("de", catalog.For(null, new string('x', 500)).Language);
    }

    [Fact]
    public void A_sign_in_result_goes_only_to_a_path_of_this_server_and_brings_a_session()
    {
        _ = PageResult.SignedIn("/", "token");
        _ = PageResult.SignedOut("/sign-in");
        Assert.Throws<ArgumentException>(() => PageResult.SignedIn("https://evil.example/", "token"));
        Assert.Throws<ArgumentException>(() => PageResult.SignedIn("//evil.example", "token"));
        Assert.Throws<ArgumentException>(() => PageResult.SignedIn("/", ""));
        Assert.Throws<ArgumentException>(() => PageResult.SignedOut("https://evil.example/"));
        Assert.Throws<ArgumentException>(() => PageResult.ShowAgain(Error.Unauthorized()));       // ShowAgain names its fields; Again does not
        Assert.Equal(429, PageResult.Again(Error.TooMany(30)).AgainStatus);                       // a lockout
        Assert.Equal(422, PageResult.Again(Error.Unauthorized("auth.failed")).AgainStatus);       // anything else
    }
}
