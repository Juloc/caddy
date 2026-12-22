using System.Text.Json;
using PartsMcp;

namespace Base.Tests;

/// <summary>The developer tool <c>tools/PartsMcp</c> (UI layer plan step 6b): its stdio loop is run in-process on the generated <c>docs/parts.json</c>.</summary>
public class PartsMcpTests
{
    private static async Task<List<JsonElement>> Talk(params string[] lines)
    {
        var output = new StringWriter { NewLine = "\n" };
        await PartsServer.RunAsync(new StringReader(string.Join('\n', lines) + "\n"), output, Repo.Root);
        return [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.Clone())];
    }

    private static string Text(JsonElement answer) => answer.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

    [Fact]
    public async Task It_starts_lists_its_tools_and_finds_the_badge_with_its_variants()
    {
        var a = await Talk(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"parts_find","arguments":{"words":"badge"}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"part_get","arguments":{"name":"Badge"}}}""");
        Assert.Equal(4, a.Count);                                                           // the notification gets no answer
        Assert.Equal("2025-03-26", a[0].GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal(["parts_find", "part_get", "tokens_find"], a[1].GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        var found = Text(a[2]);
        Assert.StartsWith("Badge", found);
        Assert.Contains("BadgeKind (Neutral/Ok/Wait/", found);
        var whole = JsonDocument.Parse(Text(a[3])).RootElement;
        Assert.Equal("Badge", whole.GetProperty("name").GetString());
        Assert.Contains("Wait", whole.GetProperty("factories").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task It_finds_tokens_and_refuses_unknown_methods_and_bad_lines_without_ending()
    {
        var a = await Talk(
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"tokens_find","arguments":{"words":"accent base"}}}""",
            """{"jsonrpc":"2.0","id":2,"method":"resources/list"}""",
            "not json",
            """[{"jsonrpc":"2.0","id":3,"method":"ping"}]""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"parts_find","arguments":{"words":"badge","more":1}}}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"part_get","arguments":{"name":"NoSuchPart"}}}""",
            """{"jsonrpc":"2.0","id":6,"method":"ping"}""");
        Assert.Contains("--accent-base", Text(a[0]));
        Assert.Equal(-32601, a[1].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32700, a[2].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32600, a[3].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, a[4].GetProperty("error").GetProperty("code").GetInt32());
        Assert.True(a[5].GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal(6, a[6].GetProperty("id").GetInt32());                                  // the loop went on to the end
    }

    [Fact]
    public async Task A_missing_data_file_is_an_error_answer_not_a_crash()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var output = new StringWriter { NewLine = "\n" };
            await PartsServer.RunAsync(new StringReader("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"parts_find","arguments":{"words":"badge"}}}""" + "\n"), output, dir);
            Assert.True(JsonDocument.Parse(output.ToString()).RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        }
        finally { Directory.Delete(dir, true); }
    }
}
