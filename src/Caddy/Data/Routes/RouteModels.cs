using System.Text.Json.Nodes;
using Base.Core;
using Caddy.Proxy;
using RouteData = Caddy.Proxy.RouteData;

namespace Caddy;

// The inputs and answers of the services of the routes and of the apply (Service/RouteServices.cs, Service/ApplyServices.cs): plain records, as the pages send and read them.

/// <summary>What the list of routes is asked: a search in the host and path, filters (<c>wait</c>, <c>login</c>, <c>apps</c>, <c>home</c>, <c>off</c>, <c>down</c>, several with commas; a route that fits one of them is listed; empty = all),
/// the place after which the page continues and the domains to show (names with commas; empty = all).</summary>
public sealed record RouteListQuery(string? Q = null, string? Filter = null, string? After = null, string? Domains = null);

/// <summary>A domain as the list of routes shows it: the name, whether it is switched on, and how many routes it has in all (not only on this page).</summary>
public sealed record RouteDomain(Guid Id, string Name, bool Enabled, int Routes);

/// <summary>
/// One row of the list of routes: a domain and, when it has one, a route of it, in the order of the tree. A route made by an app carries the shown name of the app; <c>Pending</c> says that the proxy does not yet run this route
/// as it is saved; <c>CertDays</c> the days a certificate of this host still holds (only for the row of a host).
/// </summary>
public sealed record RouteListRow(RouteDomain Domain, RouteData? Route, string? MadeByLabel, bool Pending, int? CertDays, TargetStatus? Target = null, bool StillOpen = false, string? Change = null);

/// <summary>One page of the list of routes with what the bar above it needs: how many routes apps made (the filter says it), whether any route or domain exists (the empty state), and the days before a certificate counts as running out.</summary>
public sealed record RouteList(IReadOnlyList<RouteListRow> Rows, string? Next, int FromApps, bool AnyRoute, bool AnyDomain, int WarnDays, int HomeOnly = 0, int Down = 0, IReadOnlyList<string>? Domains = null);

/// <summary>What the form of a route needs: the route (null for a new one) and the domains to choose from.</summary>
public sealed record RouteFormQuery(Guid? Id = null);

public sealed record RouteDomainChoice(Guid Id, string Name);

public sealed record RouteForm(RouteWithApp? Route, IReadOnlyList<RouteDomainChoice> Domains, IReadOnlyList<RouteTwin>? OpenTwins = null, bool StillOpen = false);

/// <summary>Another route to the same target as an app's route that is reachable without a sign-in.</summary>
public sealed record RouteTwin(Guid Id, string Address);

/// <summary>A route to save and, for a custom route, what Caddy's adapter made of its text (see <see cref="CheckCustomRoute"/>: the adapter is a call to the proxy's side and does not run inside a transaction).</summary>
public sealed record RouteSave(RouteRequest Route, JsonNode? Adapted = null);

public sealed record CustomText(string? Text);

public sealed record CustomChecked(JsonNode? Adapted);

/// <summary>Switch one thing (a route or a domain) on or off.</summary>
public sealed record ActiveChange(Guid Id, bool Enabled);

/// <summary>The administrator's choice of who reaches a route an app made: with the sign-in or without.</summary>
public sealed record AppRouteAccess(Guid Id, bool Protected);

/// <summary>Several routes together: the chosen ones of the list.</summary>
public sealed record RouteIds(IReadOnlyList<Guid> Ids, Guid? Batch = null);

/// <summary>"Rückgängig" of a delete: the batch of the bin (what was deleted together).</summary>
public sealed record BinBatch(Guid Batch);

public sealed record RoutesActive(IReadOnlyList<Guid> Ids, bool Enabled);

/// <summary>How many routes a bulk action changed.</summary>
public sealed record Changed(int Count);

/// <summary>The history of applies: a page of revisions, newest first, by cursor.</summary>
public sealed record HistoryList(Page<Revision> Revisions, Guid? LiveId);

/// <summary>A revision with its steps, and the two things its page needs: whether it is the one that runs, and the applied revision before it (where "back to the state before" leads).</summary>
public sealed record RevisionPage(Revision Revision, IReadOnlyList<RevisionStep> Steps, bool IsLive, Guid? PreviousApplied);

/// <summary>Which state is asked for an apply: the saved one, or the data of an earlier revision ("back to this one").</summary>
public sealed record PlanIn(Guid? Back = null);

/// <summary>What an apply would do, from the data alone (no call to the proxy): the changes in words, the warnings and the digest the apply must be given back (the data may not change between the look and the apply).</summary>
public sealed record ApplyPlan(string Digest, IReadOnlyList<Change> Changes, IReadOnlyList<Warning> Warnings, IReadOnlyList<PendingRow>? Rows = null, IReadOnlyList<Opening>? Opened = null);

/// <summary>What only the proxy can say about an apply: whether it answers, whether it runs something else than the last apply left, whether it runs nothing at all, and the technical change.</summary>
public sealed record ApplyLive(bool LiveReadable, bool Drift, bool LiveEmpty, IReadOnlyList<DiffLine> Diff);

/// <summary>The apply of a page: the digest the person saw, whether a difference at the proxy is accepted, and the revision to go back to (null for the saved state).</summary>
public sealed record StartApplyIn(string? Expect, bool AcceptDrift = false, Guid? Back = null);

/// <summary>
/// The answer of an apply a page started: the revision it made, and the end of the apply when it came within the time a request may wait. <c>Done</c> null with a revision: the apply still runs, the page of the revision says how far it is. Neither: nothing was applied
/// because the proxy already runs this.
/// </summary>
public sealed record ApplyStarted(Guid? RevisionId, ApplyOutcome? Done);

/// <summary>How many changes wait for an apply.</summary>
public sealed record PendingCount(int Count);

/// <summary>One route for its side panel: the route, its domain, the app that made it, whether a change waits for an apply and the days of its certificate when they are worth a mark (the list's rules).</summary>
public sealed record RouteFacts(RouteData Route, RouteDomain Domain, string? MadeByLabel, bool Pending, int? CertDays, TargetStatus? Target = null, IReadOnlyList<Caddy.Statistics.LiveLine>? Recent = null);


/// <summary>One certificate of the page with all certificates: its row, the domain it belongs to (the longest domain name that its subject ends with) and the proxy's last attempt when something knows it.</summary>
public sealed record CertificateLine(CertificateRow Cert, string Domain, CertificateAttempt? Attempt);

/// <summary>One page of the certificates (25 to a page, those that run out first on the first page); <c>Next</c> is the offset of the next page, null on the last.</summary>
public sealed record CertificateOverview(IReadOnlyList<CertificateLine> Lines, bool AnyAttempt, int? Next = null, int Total = 0, IReadOnlyList<string>? Domains = null);
