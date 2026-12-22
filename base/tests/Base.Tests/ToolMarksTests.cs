using System.Reflection;
using System.Runtime.CompilerServices;
using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Base.Tests;

/// <summary>SVC-02 (the danger of a service) and TOOL-01 (the marks, the never-list of TOOL-04, the names of tools), without a database.</summary>
public sealed class ToolMarksTests
{
    private abstract class Fake(ServiceInfo info) : Service<None, bool>
    {
        public override ServiceInfo Info => info;
        protected override ValueTask<Result<bool>> Run(Call<None> c) => ValueTask.FromResult<Result<bool>>(true);
    }

    private sealed class ReadOne() : Fake(new(Op.Read, "a.read"));
    private sealed class WriteOne() : Fake(new(Op.Write, "a.write"));
    private sealed class StepOne() : Fake(new(Op.Write, "a.write") { StepUp = "a.step" });
    private sealed class DangerWrite() : Fake(new(Op.Write, "a.write") { Danger = Danger.Dangerous });
    private sealed class ReadDangerous() : Fake(new(Op.Read, "a.read") { Danger = Danger.Dangerous });
    private sealed class StepRoutine() : Fake(new(Op.Write, "a.write") { StepUp = "a.step", Danger = Danger.Routine });
    [Tool] private sealed class PublicTool() : Fake(ServiceInfo.Public(Op.Execute));
    [Tool] private sealed class StepTool() : Fake(new(Op.Write, "a.write") { StepUp = "a.step" });
    [Tool] private sealed class SecretTool() : Fake(new(Op.Read, "a.read") { Secret = true });
    [Tool] private sealed class FineTool() : Fake(new(Op.Read, "a.read"));
    [Tool, NoTool("both")] private sealed class BothMarks() : Fake(new(Op.Read, "a.read"));
    [NoTool("not for a model")] private sealed class NoMark() : Fake(new(Op.Read, "a.read"));
    [Tool] private sealed class AVeryLongNameThatGoesOnAndOnAndOnForTooManyCharactersToBeATool() : Fake(new(Op.Read, "a.read"));

    private static void Verify(params IService[] s)
    {
        var c = new ServiceCollection();
        foreach (var x in s) c.AddSingleton(x);
        c.BuildServiceProvider().VerifyServices();
    }

    [Fact]
    public void A_danger_follows_from_the_service_unless_it_declares_more()
    {
        Assert.Equal(Danger.None, new ReadOne().Info.Danger);
        Assert.Equal(Danger.Routine, new WriteOne().Info.Danger);
        Assert.Equal(Danger.Critical, new StepOne().Info.Danger);
        Assert.Equal(Danger.Dangerous, new DangerWrite().Info.Danger);
        Verify(new ReadOne(), new WriteOne(), new StepOne(), new DangerWrite());
    }

    [Fact]
    public void A_read_with_a_danger_or_a_step_up_with_less_than_critical_stops_the_start()
    {
        Assert.Throws<InvalidOperationException>(() => Verify(new ReadDangerous()));
        Assert.Throws<InvalidOperationException>(() => Verify(new StepRoutine()));
    }

    [Fact]
    public void A_never_tool_marked_Tool_stops_the_start()
    {
        Assert.Throws<InvalidOperationException>(() => Verify(new PublicTool()));
        Assert.Throws<InvalidOperationException>(() => Verify(new StepTool()));
        Assert.Throws<InvalidOperationException>(() => Verify(new SecretTool()));
        Verify(new FineTool());
        // every service of the accounts, by its assembly
        var people = typeof(Base.Accounts.ListPeople);
        Assert.NotNull(ToolMarks.NeverBecause(people, new ServiceInfo(Op.Read, "x.read")));
    }

    [Fact]
    public void A_tool_name_is_snake_case_short_enough_and_unique()
    {
        Assert.Equal("read_items", ToolMarks.Name(typeof(StartApp.Items.ReadItems)));
        Assert.Equal("parse_html_page", ToolMarks.Name(typeof(ParseHTMLPage)));
        Assert.Throws<InvalidOperationException>(() => Verify(new AVeryLongNameThatGoesOnAndOnAndOnForTooManyCharactersToBeATool()));
    }

    private sealed class ParseHTMLPage;

    [Fact]
    public void A_service_with_no_mark_or_two_is_reported_and_does_not_stop_the_start()
    {
        var found = ToolMarks.Unmarked([new ReadOne(), new BothMarks(), new NoMark(), new FineTool(), new PublicTool()]);
        Assert.Equal(2, found.Count);
        Assert.Contains(found, f => f.StartsWith(nameof(ReadOne)));
        Assert.Contains(found, f => f.StartsWith(nameof(BothMarks)));
        Verify(new ReadOne(), new BothMarks());
    }

    private static IEnumerable<Type> ServiceTypes(Assembly a) => a.GetTypes().Where(t => !t.IsAbstract && t.BaseType is { IsGenericType: true } b && b.GetGenericTypeDefinition() == typeof(Service<,>));

    [Fact]
    public void Every_user_and_admin_service_of_the_base_and_of_the_start_app_is_marked_and_nothing_forbidden_is_a_tool()
    {
        var all = new[] { typeof(Base.Accounts.ListPeople).Assembly, typeof(Base.Web.Settings.SaveSettings).Assembly, typeof(StartApp.Items.ReadItems).Assembly }
            .SelectMany(ServiceTypes).Select(t => (IService)RuntimeHelpers.GetUninitializedObject(t)).ToList();
        Assert.True(all.Count > 40);
        Assert.Empty(ToolMarks.Unmarked(all));
        ToolMarks.Verify(all);
        Assert.All(all.Where(s => ToolMarks.IsTool(s.GetType())), s => Assert.Null(ToolMarks.NeverBecause(s.GetType(), s.Info)));
    }
}
