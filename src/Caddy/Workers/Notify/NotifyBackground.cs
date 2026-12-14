using Microsoft.Extensions.Hosting;

namespace Caddy.Notify;

/// <summary>The timed work of the notices: a round every minute (the target check runs every minute, the certificate check every few hours). The round is a method so a test runs one itself.</summary>
public sealed class NotifyBackground(NotifyRound round, TimeProvider clock, ILogger<NotifyBackground> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), stop); } catch (OperationCanceledException) { return; }
        while (!stop.IsCancellationRequested)
        {
            try { await round.RunAsync(clock.GetUtcNow(), stop); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of notices failed ({Type}).", e.GetType().Name); }
            try { await Task.Delay(Every, stop); } catch (OperationCanceledException) { return; }
        }
    }
}
