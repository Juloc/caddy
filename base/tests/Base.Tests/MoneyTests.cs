using Base.Ui;

namespace Base.Tests;

/// <summary>Money: the app formats the amount, the base shows it in a tone; Sub is a line under it.</summary>
public class MoneyTests
{
    private static string Render(IComponent c) => HtmlWriterTests.Render((ref Html h) => c.Write(ref h), HtmlWriterTests.Texts([("t.sub", "410,00 € interest")]));

    [Theory]
    [InlineData(MoneyTone.Plain, "money")]
    [InlineData(MoneyTone.In, "money in")]
    [InlineData(MoneyTone.Out, "money out")]
    [InlineData(MoneyTone.Zero, "money zero")]
    public void The_tone_is_a_class_and_the_text_is_written_as_given_and_encoded(MoneyTone tone, string css) =>
        Assert.Equal("<span class=\"" + css + "\">-9,99 € &lt;</span>", Render(new Money("-9,99 € <", tone)));

    [Fact]
    public void Plain_is_the_default_and_Sub_stands_in_a_block_under_the_amount() =>
        Assert.Equal("<span class=\"money\">-640,00 €</span><span class=\"money-sub\">410,00 € interest</span>", Render(new Money("-640,00 €") { Sub = new T("t.sub") }));
}
