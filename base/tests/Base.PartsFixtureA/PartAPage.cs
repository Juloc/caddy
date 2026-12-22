using Base.Ui;

namespace Base.PartsFixtureA;

/// <summary>The page of the first part: a path of its own and a title from the part's texts.</summary>
[Page("/part-a", PageAttribute.Public)]
public sealed class PartAPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) => page.Title("parta.title").Add(new El(Tag.P, new T("parta.greeting")));
}
