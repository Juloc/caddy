using Base.Ui;

namespace Base.PartsFixtureClash;

/// <summary>A page at the path of the first part's page: the two together must stop the start.</summary>
[Page("/part-a", PageAttribute.Public)]
public sealed class PartClashPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) => page.Title("parta.shared");
}
