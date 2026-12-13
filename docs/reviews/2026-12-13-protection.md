# Review 13 Dec 2026: protection and shield (Fable, read-only)

Area: Logic/Protection, Logic/Shield, Service/Protection, Workers/Protection, Workers/Shield. Findings before verification:

1. High: the shield's never-set (ShieldService.cs:309-316, OwnerKeysOf 371-376) does not read `fixed_addresses`; a fixed address without a recent admin session in a blocked country or list range gets 403 (ARCHITECTURE: the fixed list is never blocked).
2. Medium: `blocks release-all` (BlockCommands.cs:18) writes the guard file without the always/nolimit lines and the running app does not notice (BlockService.TickAsync 255-258).
3. Medium: rotating IPv6 addresses inside a /64 exhaust the auto-block cap (ProtectionService.cs:159-166, BlockService.cs:96-100): counted per /64, blocked per exact address.
4. Medium-low: check-then-write races on blocks without a transaction or unique index (BlockService.cs:68-81, 98-105, 123-135; 009_protection.sql:15).
5. Medium-low: gate sign-ins record the front proxy, not the visitor (`X-Gate-Client` is `{http.request.remote.host}`, ConfigBuilder.cs:261) when a front proxy is configured.
6. Low: saving the allow-list or front proxies through the settings form does not rewrite the guard file; SyncLockedAsync (BlockService.cs:204) does not filter TrustedProxies.
7. Low: `seen_signins` stops updating at 500 rows (SignIns.cs:66): the cap sits in the upsert's select.
8. Low: no total-coverage check on downloaded lists or the country file (ShieldService.cs:150-152, 228-229; CountryTable.cs:52-72): one 0.0.0.0-255.255.255.255 row on a first fetch hides every real row.
9. Low: dead and duplicated code (Rules.cs AccessLogParser only in tests; ListParsers.Drop `into`; ProtectionRows duplicates BlockService/ProtectionService SQL; OwnerKeysOf duplicates OwnerAddresses.KeysAsync; EvaluateAsync's ListAsync cap of 500).

Checked and sound: CIDR/IPv6 parsing, the atomic guard file, download caps, X-Forwarded-For only from guard.trustedProxy, admin-only permissions.

Verification: see 2026-12-13-FIXES.md.
