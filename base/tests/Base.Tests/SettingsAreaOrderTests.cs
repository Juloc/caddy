using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;

namespace Base.Tests;

/// <summary>The settings areas stand by group (round 2b, To-Do): an app's own area in a group the base also has must not make the heading come twice.</summary>
public class SettingsAreaOrderTests
{
    [Fact]
    public void An_app_area_in_Administration_and_the_base_areas_give_each_heading_once_the_apps_first()
    {
        var own = new[]
        {
            new Place("/", "app.home", Ic.List, Permissions.Session),
            new Place("/settings/mine", "app.mine", Ic.Sliders, Permissions.Session, MenuOnly: true, SettingsGroup: "settings.group.system"),
            new Place("/settings/other", "app.other", Ic.Sliders, Permissions.Session, MenuOnly: true, SettingsGroup: "settings.group.person"),
        };
        var places = BaseApp.WithBasePlaces(new BaseAppOptions("t", "T", typeof(SettingsAreaOrderTests).Assembly) { Places = own });
        var areas = places.Where(p => p.IsArea && p.Parent is null).ToList();
        var groups = areas.Select(p => p.SettingsGroup).ToList();
        Assert.Equal(groups.Distinct().Count(), groups.Zip(groups.Skip(1), (a, b) => a != b).Count(x => x) + 1);      // every group is one run: no heading twice
        Assert.Equal("settings.group.person", groups[0]);
        Assert.Equal("settings.group.system", groups[^1]);
        Assert.True(areas.FindIndex(p => p.Path == "/settings/other") < areas.FindIndex(p => p.Path == "/account"));
        Assert.True(areas.FindIndex(p => p.Path == "/settings/mine") < areas.FindIndex(p => p.Path == "/settings/installation"));
        Assert.Equal("/", places[0].Path);      // a place that is no area keeps its slot
    }
}
