using System.Buffers;
using System.Text;
using Base.Ui;
using Caddy.Dns;
using Caddy.Pages;
using Caddy.Proxy;
using Caddy.Services;

namespace Caddy.Tests;

/// <summary>The folded-open detail of a provider row (the account and the last calls) renders for no call, one call and several calls; it once answered 500 because a row of panels was given a weight above 6.</summary>
public class ProviderDetailTests
{
    private static readonly IReadOnlyDictionary<string, TextSet> Sets = Texts.Load(typeof(Page).Assembly, typeof(CaddyHost).Assembly);
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 5, 7, TimeSpan.Zero);

    private static string Render(int calls, string kind)
    {
        var view = new ProviderView(Guid.NewGuid(), kind, "Main", "12345", "", At, true);
        var list = Enumerable.Range(0, calls).Select(i => new ProviderCallView(At, i % 2 == 0 ? "read" : "write", "a.example.com", i % 2 == 0, null, 40 + i)).ToList();
        var buffer = new ArrayBufferWriter<byte>();
        var h = new Html(buffer, Sets["en"]);
        ProvidersPage.Detail(ref h, new ProviderRow(view, list, null, null, [new ProviderDomain(Guid.NewGuid(), "a.example.com", true)]));
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void The_detail_of_a_provider_row_renders_with_any_number_of_calls(int calls)
    {
        var html = Render(calls, DnsKinds.Netcup);
        Assert.Contains("a.example.com", html);
        Assert.DoesNotContain("panel-row", html);
    }
}
