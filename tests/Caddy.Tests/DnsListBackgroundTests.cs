using Base.Core;
using Caddy.Dns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Caddy.Tests;

/// <summary>The lists the domain pages show are filled without anybody asking.</summary>
public class DnsListBackgroundTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static DnsListBackground Worker(PagesKit kit, TimeProvider clock, TimeSpan? startAfter = null) =>
        new(kit.App.Services.GetRequiredService<DnsService>(), kit.Store, clock, NullLogger<DnsListBackground>.Instance, startAfter);

    [Fact]
    public async Task After_a_start_the_list_is_held_without_any_page_asking()
    {
        await using var kit = await PagesKit.StartAsync();
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var (_, id) = await kit.AddDomainAsync();
        Assert.Contains("have not been read", await kit.PageAsync($"/domains/{id}", admin));
        Assert.Equal(0, kit.Dns.Lists);                                                          // and without the worker nothing asks

        using var worker = Worker(kit, TimeProvider.System, TimeSpan.Zero);
        await worker.StartAsync(default);
        var held = kit.App.Services.GetRequiredService<DnsService>();
        for (var i = 0; i < 200 && await held.HeldAsync(id, default) is null; i++) await Task.Delay(50);
        await worker.StopAsync(default);

        var page = await kit.PageAsync($"/domains/{id}", admin);
        Assert.Contains("203.0.113.21", page);
        Assert.Equal(1, kit.Dns.Lists);                                                          // the GET asked nothing
        Assert.Equal(0, kit.Dns.Updates);
    }

    [Fact]
    public async Task A_provider_out_of_reach_is_asked_again_after_a_quarter_of_an_hour()
    {
        await using var kit = await PagesKit.StartAsync();
        var (_, id) = await kit.AddDomainAsync("example.com");
        var clock = new Clock();
        var worker = Worker(kit, clock);
        kit.Dns.Failure = new Error(ErrorKind.Failed, "dns.unreachable", "x");
        await worker.RoundAsync(default);
        var asked = kit.Dns.Lists;
        kit.Dns.Failure = null;
        clock.Now += TimeSpan.FromMinutes(14);
        await worker.RoundAsync(default);
        Assert.Equal(asked, kit.Dns.Lists);                                                      // no loop
        clock.Now += TimeSpan.FromMinutes(2);
        await worker.RoundAsync(default);
        Assert.Equal(asked + 1, kit.Dns.Lists);
        Assert.NotNull(await kit.App.Services.GetRequiredService<DnsService>().HeldAsync(id, default));
    }

    [Fact]
    public async Task A_failing_domain_does_not_stop_the_others_and_is_asked_again_only_at_the_next_round()
    {
        await using var kit = await PagesKit.StartAsync();
        var (provider, broken) = await kit.AddDomainAsync("example.com");
        var (_, fine) = await kit.AddDomainAsync("example.org");
        var clock = new Clock();
        var worker = Worker(kit, clock);
        var held = kit.App.Services.GetRequiredService<DnsService>();

        // the first one in the order fails, the second is read all the same
        kit.Dns.OnList = () => { kit.Dns.Failure = new Error(ErrorKind.Failed, "dns.login_failed", "x"); return Task.CompletedTask; };
        kit.Dns.OnListed = () => kit.Dns.Failure = null;
        await worker.RoundAsync(default);
        Assert.Null(await held.HeldAsync(broken, default));
        Assert.NotNull(await held.HeldAsync(fine, default));
        Assert.Equal(2, kit.Dns.Lists);

        await worker.RoundAsync(default);
        clock.Now += TimeSpan.FromHours(5);
        await worker.RoundAsync(default);
        Assert.Equal(2, kit.Dns.Lists);                                                          // no loop

        clock.Now += TimeSpan.FromHours(2);
        await worker.RoundAsync(default);
        Assert.Equal(4, kit.Dns.Lists);                                                          // the next round: both
        Assert.NotNull(await held.HeldAsync(broken, default));

        // a domain that got another name, and a new one, are read at the next look; the rest waits for its round
        await kit.ExecAsync("update domains set name = 'example.net' where id = $1", fine);
        await kit.Store.CreateDomainAsync(new Caddy.Proxy.DomainData(Guid.Empty, "example.test", "single", true, "dns", provider, true));
        await worker.RoundAsync(default);
        Assert.Equal(6, kit.Dns.Lists);
    }
}
