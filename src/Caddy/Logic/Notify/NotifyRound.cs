using System.Globalization;
using System.Net;
using System.Text;
using Base.Accounts;
using Base.Data;
using Base.Ui;
using Base.Web;
using Base.Web.Notifications;
using Caddy.Proxy;
using Npgsql;

namespace Caddy.Notify;

/// <summary>What one notice says, in the words of one language: the same for the bell and for the hub (CONTRACT-04, SHELL-05).</summary>
public sealed record Notice(string Kind, string Level, string Title, string Body, string Link, string Key, string Dedupe);

/// <summary>
/// One round of the notices (docs/DECISIONS.md, "Notices"): reads which targets do not answer and which certificates are in trouble, asks <see cref="NotifyRules"/> what is new, and tells the administrators. Each notice is first
/// written to <c>notify_told</c> and queued in the hub's outbox in ONE transaction (CONTRACT-04: the message exists exactly when the "told" row does, so a restart repeats nothing); after the commit the bell and the phone's push
/// get the same notice for every person who holds the role admin (<see cref="Notifier.SendAsync"/>, SHELL-05: never inside the write). A fault in one notice never stops the next. No host name is cut and no address is written: the texts name the host only.
/// </summary>
public sealed class NotifyRound(NpgsqlDataSource db, HubMessages messages, Notifier notifier, TargetView targets, TargetProbes probes, CertificateService certificates, ProxyStore store, TextCatalog texts, ILogger<NotifyRound> log)
{
    private const string Down = "down:", Cert = "cert:";

    public async Task RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var told = (await db.QueryAsync("select key, told_on from notify_told", r => (Key: r.GetString(0), On: r.GetFieldValue<DateOnly>(1)), ct)).ToDictionary(x => x.Key, x => x.On, StringComparer.Ordinal);
        await TargetsAsync(now, told, ct);
        await CertificatesAsync(now, told, ct);
    }

    private async Task TargetsAsync(DateTimeOffset now, Dictionary<string, DateOnly> told, CancellationToken ct)
    {
        var states = targets.States();
        foreach (var (route, status) in states)
        {
            var key = Down + route.Id.ToString("N");
            var call = NotifyRules.Target(status.State, status.Since, now, told.ContainsKey(key));
            if (call == TargetCall.Nothing) continue;
            var link = "/routes/" + route.Id.ToString("D");
            var host = route.Host;
            Notice Make(TextSet words) => call == TargetCall.Down
                ? new Notice("caddy.target", "danger", Cut(Say(words, "notify.down.title", ("host", host)), HubMessage.MaxTitle), Say(words, "notify.down.body"), link, key, key)
                : new Notice("caddy.target", "ok", Cut(Say(words, "notify.back.title", ("host", host)), HubMessage.MaxTitle), Say(words, "notify.back.body"), link, key, Cut(key + ":" + now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture), HubMessage.MaxDedupe));
            await TryTellAsync(key, NotifyRules.Day(now), now, Make, forget: call == TargetCall.Back, ct);
        }
        // a route that is gone (deleted, switched off, its domain switched off) takes its open outage with it, silently; an empty list is an app that has not probed yet, never "all gone"
        if (probes.Routes.Count == 0) return;
        var live = probes.Routes.Select(r => Down + r.Id.ToString("N")).ToHashSet(StringComparer.Ordinal);
        foreach (var key in told.Keys.Where(k => k.StartsWith(Down, StringComparison.Ordinal) && !live.Contains(k))) await ForgetAsync(key, ct);
    }

    private async Task CertificatesAsync(DateTimeOffset now, Dictionary<string, DateOnly> told, CancellationToken ct)
    {
        var snapshot = await store.SnapshotAsync(ct);
        var rows = await certificates.ListAsync(ct, snapshot);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var key = Cert + row.Subject;
            seen.Add(key);
            told.TryGetValue(key, out var on);
            var call = NotifyRules.Certificate(row.NotAfter, now, told.ContainsKey(key) ? on : null);
            if (call == CertCall.Nothing)
            {
                if (told.ContainsKey(key) && row.NotAfter is { } end && (end - now).TotalDays >= NotifyRules.CertDays) await ForgetAsync(key, ct);   // renewed: the next trouble is told afresh
                continue;
            }
            var domain = snapshot.Domains.Where(d => row.Subject.Equals(d.Name, StringComparison.OrdinalIgnoreCase) || row.Subject.EndsWith("." + d.Name, StringComparison.OrdinalIgnoreCase)).OrderByDescending(d => d.Name.Length).FirstOrDefault();
            var link = domain is null ? "/domains" : "/domains/" + domain.Id.ToString("D");
            var days = Math.Max(0, row.DaysLeft ?? 0);
            Notice Make(TextSet words) => call == CertCall.Expired
                ? new Notice("caddy.cert", "danger", Cut(Say(words, "notify.cert.expired.title", ("host", row.Subject)), HubMessage.MaxTitle), Say(words, "notify.cert.expired.body"), link, Cut(key, NotificationRules.MaxKey), Cut(key + ":" + NotifyRules.Day(now).ToString("yyyyMMdd", CultureInfo.InvariantCulture), HubMessage.MaxDedupe))
                : new Notice("caddy.cert", "warn", Cut(Say(words, "notify.cert.soon.title", ("host", row.Subject)), HubMessage.MaxTitle), Plural(words, "notify.cert.soon.body", days), link, Cut(key, NotificationRules.MaxKey), Cut(key + ":" + NotifyRules.Day(now).ToString("yyyyMMdd", CultureInfo.InvariantCulture), HubMessage.MaxDedupe));
            await TryTellAsync(key, NotifyRules.Day(now), now, Make, forget: false, ct);
        }
        foreach (var key in told.Keys.Where(k => k.StartsWith(Cert, StringComparison.Ordinal) && !seen.Contains(k))) await ForgetAsync(key, ct);
    }

    private async Task TryTellAsync(string key, DateOnly day, DateTimeOffset now, Func<TextSet, Notice> make, bool forget, CancellationToken ct)
    {
        try
        {
            if (!await WriteAsync(key, day, now, make(texts.For(null)), forget, ct)) return;   // the hub has one text per message: the default language
            foreach (var (person, language) in await AdminsAsync(ct))
            {
                var notice = make(texts.For(language));   // the bell and the push speak the person's language
                try { await notifier.SendAsync(person, new NotificationDraft(notice.Kind, notice.Title, notice.Body, notice.Link, notice.Level, notice.Key), ct); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A notice could not be sent to a person ({Type}).", e.GetType().Name); }   // never the text
            }
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException or ArgumentException) { log.LogWarning("A notice failed ({Type}).", e.GetType().Name); }
    }

    /// <summary>The "told" row and the hub's message in one transaction; false when there was nothing to write (told already: another round got there first).</summary>
    internal async Task<bool> WriteAsync(string key, DateOnly day, DateTimeOffset now, Notice notice, bool forget, CancellationToken ct)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        var changed = forget
            ? await tx.ExecAsync("delete from notify_told where key = $1", ct, key)
            : await tx.ExecAsync("insert into notify_told (key, told_on, told_at) values ($1, $2, $3) on conflict (key) do update set told_on = excluded.told_on, told_at = excluded.told_at where notify_told.told_on < excluded.told_on", ct, key, day, now);
        if (changed != 1) { await tx.CommitAsync(ct); return false; }
        await messages.QueueAsync(tx, new HubMessage(notice.Kind, notice.Title, notice.Body, HubAudience.OfRole(Roles.Admin), notice.Link, notice.Dedupe), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task ForgetAsync(string key, CancellationToken ct)
    {
        try { await db.ExecAsync("delete from notify_told where key = $1", ct, key); }
        catch (NpgsqlException e) { log.LogWarning("An old notice could not be forgotten ({Type}).", e.GetType().Name); }
    }

    /// <summary>Everybody who holds Caddy's role admin and can sign in.</summary>
    private async Task<List<(Guid Id, string? Language)>> AdminsAsync(CancellationToken ct) =>
        [.. await db.QueryAsync("select u.id, (select value #>> '{}' from user_settings where user_id = u.id and key = 'lang') from users u where u.state = $1 and $2 = any(u.roles) order by u.id", r => (r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1)), ct, PersonState.Active, Roles.Admin)];

    private static string Say(TextSet words, string key, params (string Name, string Value)[] values)
    {
        var s = WebUtility.HtmlDecode(Encoding.UTF8.GetString(words.Get(key)));
        foreach (var (name, value) in values) s = s.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return Line(s);
    }

    private static string Plural(TextSet words, string key, int n) =>
        Line(WebUtility.HtmlDecode(Encoding.UTF8.GetString(words.GetPlural(key, n))).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

    private static string Line(string text)
    {
        var line = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return line.Length == 0 ? "-" : line;
    }

    private static string Cut(string text, int max)
    {
        if (text.Length <= max) return text;
        var n = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
        return text[..n].TrimEnd();
    }
}
