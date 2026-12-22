using System.Text.Json;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Base.Tests;

/// <summary>A tool whose service says <c>Transient = true</c> (mail, the AI) is marked in the list and in each of its results, and no other tool is (TOOL-01).</summary>
public sealed class ToolTransientTests
{
    private abstract class Fake(ServiceInfo info) : Service<Guid, string>
    {
        public override ServiceInfo Info => info;
        protected override ValueTask<Result<string>> Run(Call<Guid> c) => ValueTask.FromResult<Result<string>>("x");
    }

    [Tool] private sealed class ReadMail() : Fake(new(Op.Read, "a.read") { Transient = true });
    [Tool] private sealed class ReadNote() : Fake(new(Op.Read, "a.read"));

    [Fact]
    public void A_transient_service_is_marked_in_the_list_and_in_its_result()
    {
        var catalog = ToolCatalog.Build([new ReadMail(), new ReadNote()], _ => new StringReader("read_mail = Reads a mail.\nread_note = Reads a note.\n"));

        // the list entry carries the mark in its _meta, the other one carries none
        var mail = catalog.ByName["read_mail"];
        Assert.True(mail.Transient);
        using var listed = JsonDocument.Parse(mail.ListJson);
        Assert.True(listed.RootElement.GetProperty("_meta").GetProperty("transient").GetBoolean());
        Assert.Equal("Reads a mail.", listed.RootElement.GetProperty("description").GetString());
        var note = catalog.ByName["read_note"];
        Assert.False(note.Transient);
        using var plain = JsonDocument.Parse(note.ListJson);
        Assert.False(plain.RootElement.TryGetProperty("_meta", out _));

        // the result of the call carries it in its _meta too, and a result of another tool does not
        Assert.True(Result(mail.Transient).GetProperty("_meta").GetProperty("transient").GetBoolean());
        Assert.False(Result(note.Transient).TryGetProperty("_meta", out _));
    }

    private static JsonElement Result(bool transient)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            ToolDoor.WriteMeta(w, transient);
            w.WriteEndObject();
        }
        return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
    }
}
