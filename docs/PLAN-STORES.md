# Plan: Caddy's stores onto the request's connection (no stopgap left)

Why: the stores (`AppStore`, `BlockService`, `DnsService`, …) open their own connections, so about 85 services are `Op.Execute` only because of that, and several pages declare extra trips (DECISIONS: "the stopgap of the stores"; the owner's order of 13 December: no stopgaps). Waits for base ask 10: a public read interface shared by `SqlScope` and `SqlTx` (named `ISqlRead` here), so one read serves a read service and a write service without a second copy.

## The shape (every area the same)

- **Logic reads** take `ISqlRead sql` (a read service passes `c.Sql`, a write service `c.Tx`). **Logic writes** take `SqlTx tx`. A store keeps no `NpgsqlDataSource`; what it still needs (settings, clock, secret box) stays in its constructor.
- **Services**: `Op.Read` with `c.Sql`, `Op.Write` with `c.Tx`. No `c.Wrote()` in them (the framework sees the write). `Op.Execute` stays only where base's definition says so: a call to another server (the DNS provider, Caddy's admin API, a certificate check), the DuckDB statistics (not PostgreSQL). Such a service opens its own `SqlTx.BeginAsync` for its database part and says why in one comment line, without the word stopgap.
- **Workers** (background services) have no request: each run opens `SqlTx.BeginAsync(write)` or a `SqlScope(read)` and passes it down, commits, and disposes.
- **Budgets**: the `[Budget(Trips = …)]` declarations that exist only for the stores (gate, DNS records, protection guard, apply live, routes pending, certificates) go; the page budget test proves the default holds.
- **Tests**: the existing tests stay green; a rule test lists the area's services and fails on `Op.Execute` outside a named list of outside calls.

## Slices (one builder each, one branch each, no shared files except one line each in `CaddyHost.cs`)

1. **Apps**: `Logic/Apps/*`, `Service/Apps/*`, `Workers/Apps/AppApplier.cs`, the calls in `Pages/Settings/ProxySettings*`.
2. **Protection**: `Logic/Protection/*`, `Service/Protection/*`, `Workers/Protection/*`, the calls in `Service/Gate/GateEndpoints.cs` and `Workers/Statistics/AccessLogReader.cs`.
3. **DNS and DDNS**: `Logic/Dns/*`, `Service/Dns/*`, `Workers/Dns/*`.
4. **Proxy, revisions, certificates, gate, shield, overview, menu counts**: planned on its own after 1 to 3. The apply keeps its own connection and its advisory lock (it calls Caddy's admin API: Execute by definition); `RevisionStore`'s reads for the pages move.

Done means: no `stopgap` line about the stores left in `src/`, the full check green (with walkthrough), the pages looked at on 375 and 1440, light and dark, by the chief.
