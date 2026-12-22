using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using static Base.Tests.ToolDoorTests;

namespace Base.Tests;

/// <summary>A write that cannot be undone by nature (<see cref="ServiceInfo.NoUndo"/>, decision 556: Mail's send): only with Danger Dangerous, marked in the list, and the undo of its line is refused (TOOL-06).</summary>
public sealed class ToolNoUndoTests
{
    private abstract class Fake(ServiceInfo info) : Service<Guid, None>
    {
        public override ServiceInfo Info => info;
        protected override ValueTask<Result<None>> Run(Call<Guid> c) => ValueTask.FromResult<Result<None>>(new None());
    }

    [Tool] private sealed class SendMail() : Fake(new(Op.Write, "a.write") { Danger = Danger.Dangerous, NoUndo = true });
    [Tool] private sealed class SendRoutine() : Fake(new(Op.Write, "a.write") { NoUndo = true });
    [Tool] private sealed class SendCritical() : Fake(new(Op.Write, "a.write") { Danger = Danger.Critical, NoUndo = true });
    [Tool] private sealed class DropNote() : Fake(new(Op.Write, "a.write") { Danger = Danger.Dangerous });

    private static ToolCatalog Catalog(params IService[] s) =>
        ToolCatalog.Build(s, _ => new StringReader(string.Concat(s.Select(x => ToolMarks.Name(x.GetType()) + " = Does something.\n"))));

    [Fact]
    public void NoUndo_without_Dangerous_refuses_to_start()
    {
        Assert.Contains("NoUndo", Assert.Throws<InvalidOperationException>(() => Catalog(new SendRoutine())).Message);
        Assert.Contains("NoUndo", Assert.Throws<InvalidOperationException>(() => Catalog(new SendCritical())).Message);
        var services = new ServiceCollection();
        services.AddSingleton<IService>(new SendRoutine());
        Assert.Contains("NoUndo", Assert.Throws<InvalidOperationException>(() => services.BuildServiceProvider().VerifyServices()).Message);
        Assert.NotNull(Catalog(new SendMail()));          // dangerous: starts
    }

    [Fact]
    public void The_list_marks_a_NoUndo_tool_and_no_other()
    {
        var catalog = Catalog(new SendMail(), new DropNote());
        Assert.True(catalog.ByName["send_mail"].NoUndo);
        using var marked = JsonDocument.Parse(catalog.ByName["send_mail"].ListJson);
        Assert.True(marked.RootElement.GetProperty("_meta").GetProperty("noUndo").GetBoolean());
        Assert.False(marked.RootElement.GetProperty("_meta").TryGetProperty("transient", out _));
        Assert.False(catalog.ByName["drop_note"].NoUndo);
        using var plain = JsonDocument.Parse(catalog.ByName["drop_note"].ListJson);
        Assert.False(plain.RootElement.TryGetProperty("_meta", out _));
    }

    [Fact]
    public async Task The_undo_of_a_NoUndo_line_answers_tool_no_undo_and_changes_nothing()
    {
        await using var db = await TestDb.CreateAsync(migrate: false);
        var (kit, _) = await StartAsync(db);
        await using var _k = kit;
        var mia = await kit.AddPersonAsync("mia", "member");
        var id = Guid.NewGuid();
        var line = await db.ScalarAsync<long>(
            "insert into account_audit (user_name, event, detail, user_id) values ('mia', 'tool.call', $1, $2) returning id", $"via=hub client=the_laptop tool=send_mail result=ok mode=approved id={id:D}", mia.Id);
        var before = await db.ScalarAsync<long>("select count(*) from account_audit");

        var provider = new ServiceCollection().AddSingleton(Catalog(new SendMail())).BuildServiceProvider();
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        Assert.NotNull(await request.ResolveCallerAsync(mia.Token, TestContext.Current.CancellationToken));
        var answer = await request.Run(new ReadToolUndo(provider), line, TestContext.Current.CancellationToken);

        Assert.False(answer.Ok);
        Assert.Equal("tool_no_undo", answer.Error!.Code);
        Assert.Equal(before, await db.ScalarAsync<long>("select count(*) from account_audit"));
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from ai_changes"));

        // without the mark the same line is just "not found" (nothing to undo)
        var other = new ServiceCollection().AddSingleton(Catalog(new DropNote())).BuildServiceProvider();
        var plain = await request.Run(new ReadToolUndo(other), line, TestContext.Current.CancellationToken);
        Assert.Equal("tool.undo_unavailable", plain.Error!.Code);
    }

    [Fact]
    public void The_texts_of_the_refusal_and_the_note_exist_in_both_languages()
    {
        foreach (var file in new[] { "en", "de" })
        {
            var text = Repo.Read("src", "Base.Web", "Texts", file + ".txt");
            Assert.Contains("err.tool_no_undo = ", text);
            Assert.Contains("aiact.no_undo = ", text);
        }
    }
}
