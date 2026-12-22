using Base.Ui;

namespace Base.PartsFixtureB;

/// <summary>The page of the second part: its own path, its own texts and file, nothing that clashes with the first part.</summary>
[Page("/part-b", PageAttribute.Public)]
public sealed class PartBPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) => page.Title("partb.title").Add(new El(Tag.P, new T("partb.greeting")));
}
