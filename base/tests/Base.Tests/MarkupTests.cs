using System.Buffers;
using System.Text;
using Base.Ui;

namespace Base.Tests;

public class MarkupTests
{
    [Fact]
    public void Markup_writes_what_its_function_writes()
    {
        var all = Texts.Load(typeof(Page).Assembly);
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, all["en"]);
        IComponent part = new Markup((ref Html w) => { w.Text("a<b"); w.Rate(1_500_000); });
        part.Write(ref h);
        Assert.Equal("a&lt;b1.5 MB/s", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }
}
