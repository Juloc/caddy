using Base.Ui;

namespace Base.Tests;

/// <summary>DayLead: the words of DayLabel in a span with a class that holds the width.</summary>
public class DayLeadTests
{
    [Fact]
    public void Today_and_yesterday_are_words_in_a_day_lead_span()
    {
        var today = new DateOnly(2026, 1, 5);
        string Render(DateOnly d) => HtmlWriterTests.Render((ref Html h) => new DayLead(d, today).Write(ref h), HtmlWriterTests.Texts(("day.today", "Today"), ("day.yesterday", "Yesterday")));
        Assert.Equal("<span class=\"day-word\">Today</span>", Render(today));
        Assert.Equal("<span class=\"day-word\">Yesterday</span>", Render(today.AddDays(-1)));
    }
}
