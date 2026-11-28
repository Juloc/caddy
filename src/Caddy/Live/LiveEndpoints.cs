using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Caddy.Protection;
using Caddy.Proxy;
using Caddy.Statistics;

namespace Caddy.Live;

/// <summary>
/// One server-sent stream per open, visible page (ARCHITECTURE.md, section 6, "Live streams"): <c>/api/live/overview</c>, <c>/api/live/protection</c>, <c>/api/live/stats?host=</c>. A stream first sends
/// the whole state as one <c>snapshot</c> event, then, once a second at most, a <c>change</c> event that holds only the values that differ from what that stream sent before. Every value comes from
/// memory (the reader's counters, protection's and the proxy's cached views, the engine's flags): a tick never asks a database. Limits: at most <see cref="AccessLogReader.MaxStreams"/> streams (shared
/// with the live log), 1 event a second, 10 minutes a stream (then an <c>end</c> event: a visible page opens a new one), a comment line every 25 seconds when nothing changed.
/// </summary>
internal static class LiveEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // not readonly only so that a test can shorten them
    internal static TimeSpan Lifetime = TimeSpan.FromMinutes(10), Heartbeat = TimeSpan.FromSeconds(25), Tick = TimeSpan.FromSeconds(1);

    public static void MapLive(this IEndpointRouteBuilder app)
    {
        // the overview is for every role (numbers only); what holds addresses (protection) is added for an administrator
        app.MapGet("/api/live/overview", (AccessLogReader reader, ProxyLive proxy, ProtectionService protection, HttpContext ctx) =>
        {
            var admin = ctx.Items["base.identity"] is SessionIdentity who && who.Has(Roles.Admin);
            return Serve(ctx, reader, async ct =>
            {
                await reader.EnsureTodayAsync(ct);
                var values = new Dictionary<string, object?>();
                var today = reader.Today.Snapshot();
                values["requests"] = new { today.Requests, today.ErrorRate, today.Hours, hosts = reader.Today.TopHosts(3) };
                values["proxy"] = await proxy.CurrentAsync(ct);
                if (admin)
                {
                    var p = await protection.LiveAsync(ct);
                    values["protection"] = new { p.Status.ActiveBlocks, p.Status.LimitedToday, p.Status.LimiterBlocksToday, limitedHours = p.LimitedHours, lastBlocks = p.LastBlocks.Select(b => new { b.Id, b.Address, b.Reason, b.Source, b.CreatedAt, b.ExpiresAt }) };
                }
                return values;
            });
        });

        app.MapGet("/api/live/protection", (AccessLogReader reader, ProtectionService protection, HttpContext ctx) =>
            Serve(ctx, reader, async ct =>
            {
                var p = await protection.LiveAsync(ct); var s = p.Status;
                return new Dictionary<string, object?>
                {
                    ["counts"] = new { s.ActiveBlocks, s.LimitedToday, s.LimiterBlocksToday, s.ClientsLimitedToday, s.BlockedToday, s.Overflow, s.FileError, limitedHours = p.LimitedHours, rateHours = p.RateHours, blockedHours = p.BlockedHours },
                    ["ruleActions"] = s.RuleActions, ["events"] = s.Events, ["suggestions"] = s.Suggestions, ["limiterBlocks"] = s.LimiterBlocks, ["lastBlocks"] = p.LastBlocks,
                };
            })).RequireRole(Roles.Admin);   // addresses

        app.MapGet("/api/live/stats", async (string? host, AccessLogReader reader, HttpContext ctx) =>
        {
            if (host is { Length: > 253 }) return Error.Invalid("stats.host", "Unknown host.").ToHttp();
            var h = string.IsNullOrWhiteSpace(host) ? null : host.Trim().ToLowerInvariant();
            return await Serve(ctx, reader, async ct =>
            {
                await reader.EnsureTodayAsync(ct);
                var m = reader.Meters; var t = reader.Today.Snapshot(h);
                return new Dictionary<string, object?>
                {
                    ["today"] = t,
                    ["reader"] = new { m.Lines, m.Rows, m.Offset, m.Gaps, m.Skipped, m.StatsOn },
                    ["ring"] = new { last = reader.LastSeq },
                };
            });
        }).RequireRole(Roles.Admin);   // the numbers per host are the statistics page's
    }

    private static async Task<IResult> Serve(HttpContext ctx, AccessLogReader reader, Func<CancellationToken, Task<Dictionary<string, object?>>> sample)
    {
        if (!reader.TryWatch()) return Error.Conflict("stats.live_busy", "Too many live views are open.").ToHttp();
        var stop = ctx.RequestAborted;
        try
        {
            ctx.Response.Headers.ContentType = "text/event-stream"; ctx.Response.Headers.CacheControl = "no-store"; ctx.Response.Headers["X-Accel-Buffering"] = "no";
            var clock = (ctx.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System);   // CODE-05
            var sent = new Dictionary<string, string>(); var until = clock.GetUtcNow().Add(Lifetime); var lastWrite = clock.GetUtcNow();
            var first = true;
            while (!stop.IsCancellationRequested && clock.GetUtcNow() < until)
            {
                var now = await sample(stop);
                var changed = new Dictionary<string, JsonElement>();
                foreach (var (key, value) in now)
                {
                    var text = JsonSerializer.Serialize(value, Json);
                    if (sent.TryGetValue(key, out var old) && old == text) continue;
                    sent[key] = text; changed[key] = JsonSerializer.SerializeToElement(value, Json);
                }
                if (changed.Count > 0 || first)
                {
                    await ctx.Response.WriteAsync($"event: {(first ? "snapshot" : "change")}\ndata: {JsonSerializer.Serialize(changed, Json)}\n\n", stop); lastWrite = clock.GetUtcNow();
                }
                else if (clock.GetUtcNow() - lastWrite >= Heartbeat) { await ctx.Response.WriteAsync(": keep\n\n", stop); lastWrite = clock.GetUtcNow(); }
                first = false;
                await ctx.Response.Body.FlushAsync(stop);
                await Task.Delay(Tick, stop);
            }
            if (!stop.IsCancellationRequested) { await ctx.Response.WriteAsync("event: end\ndata: {}\n\n", stop); await ctx.Response.Body.FlushAsync(stop); }
        }
        catch (OperationCanceledException) { }
        finally { reader.Unwatch(); }
        return Results.Empty;
    }
}
