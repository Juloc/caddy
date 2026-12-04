using Base.Core;
using Base.Data;
using Caddy.Proxy;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Caddy.Dns;

/// <summary>Sleeps until the nearest due job (or a poke), runs what is due, and sleeps again: nothing polls a database every second (budget of section 6).</summary>
public sealed class DdnsBackground(DdnsRunner runner, TimeProvider clock, ILogger<DdnsBackground> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await runner.RunDueAsync(stop);
                var next = await runner.NextDueAsync(stop);
                var wait = next is { } t ? t - clock.GetUtcNow() : TimeSpan.FromMinutes(5);
                await runner.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 1, 300)), stop);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning(e, "The DDNS loop failed"); try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (OperationCanceledException) { return; } }
        }
    }
}
