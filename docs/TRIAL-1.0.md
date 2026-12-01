# Caddy 1.0 with the real proxy: the trial and the update

The plan for trying Caddy on base 1.0 with a real proxy, real upstreams and real data, and then updating the live installation. A work note: it goes away after the update. Steps marked **OWNER** need his yes in the chat.

## What is already known (2026-12-01)

- On a copy of the live database and data folder (no internet, deleted afterwards): the five new migrations ran on real data, all 23 pages answer within 100 ms and within their budgets, statistics read the real file, the pages fit at 375 px light and dark.
- Not known: the apply built by the 1.0 code against a real proxy, the gate through a protected host, a certificate, a DNS write, the new guard (the "always" lines) in the real proxy.

## Phase 1: a trial beside live (live is not touched)

A second stack `caddy-trial` on the same server, next to the live stack, removed at the end.

1. **Copies.** The live database (`pg_dump`), the app's data folder and the proxy's data volume (its certificates, so the trial orders nothing) are copied into the trial's own volumes. Read-only on live.
2. **Safety in the copy, before the trial app starts:** every DDNS job paused (it would otherwise write the real address records), ACME on Let's Encrypt staging (an order by mistake costs nothing), the block-list download off (the trial uses the copied lists).
3. **The stack:** the 1.0 app image and the new proxy image, built on the server from `dev`; the trial proxy joins the same Docker networks as the live proxy (so it reaches every upstream) and publishes only `127.0.0.1:18443` and `127.0.0.1:18080` on the server. The trial app has no published port; it is reached through an SSH tunnel.
4. **Apply** from the trial app: the 1.0 code builds the configuration for the trial proxy. Then **compare every host**: the live proxy (443) and the trial proxy (18443) asked the same request on the server (`--resolve`): status, `Location`, a hash of the body. Every difference is explained or fixed.
5. **The gate:** sign in through a protected host on the trial proxy (the owner, in his browser, through the tunnel).
6. **Protection:** a block made on the trial page refuses a test address at the trial proxy; an exception and a signed-in device get through a burst over the rate limit (the "always" lines in the real proxy).
7. **Statistics and live views:** requests sent through the trial proxy show on the trial's statistics and live log.
8. **OWNER, optional:** one DNS write through the pages (a throwaway `TXT` record, then deleted) and one staging certificate for a throwaway name.
9. **Remove the trial:** containers, volumes, networks, images and the copies.

## Phase 1, done (2026-12-01)

On the live server beside live, removed afterwards (containers, volumes, images, files):
- **Apply:** the 1.0 code built the configuration for a real proxy and applied it, all eight steps ok, once the probe address named the trial's proxy (`proxy.probeAddress`; the default `caddy:443` is the live service's name).
- **Every host compared** with live, the same request on the server: 27 of 30 the same in status, `Location` and body. The three others are expected: the app's own host shows the 1.0 sign-in instead of the 0.x page, and the two protected hosts lead to `/gate/…` instead of `/#/gate/…`.
- **The gate end to end:** a sign-in, the ticket, the hand-off to the protected host and its own page (200). The gate refused port 18443 until `gate.publicPort` named it, which is right.
- **Protection and statistics:** the guard file held the twelve `always` lines (exceptions and the owner's devices); the trial counted its own log.
- **DNS through the pages:** a throwaway `TXT` record created, read back from the provider and deleted again (the provider's list confirms it is gone).
- **Certificates:** not proven. With `acme.staging` on, the trial's proxy did not use the copied certificates (they are kept per issuer) and asked the staging service for all six names through the real DNS; the challenges failed (the provider serves new records only after minutes); four challenge `TXT` values were still served for a while and were gone from every name server about half an hour later (Caddy cleans up after a failed challenge, the provider is slow). The trial's proxy was stopped; with the copied certificates also under the staging issuer's folder it ordered nothing. A real order stays untested until a certificate is due.

## Phase 2: the update (OWNER: yes to the release, yes to the update)

1. **Release** Caddy 1.0.0: `dev` into `main`, tag, the two images, a GitHub Release with notes.
2. **Backup right before:** a `pg_dump` of the live database and copies of the volumes `data` and `caddy`, kept until the owner says the update is fine.
3. **The update:** the two image tags in the stack file of the owner's stack repository, deployed by Dockhand. Run detached, never from a terminal whose connection goes through this Caddy.
4. **Checks after:** every host answers as before (the compare of phase 1 against the live proxy), the overview says the proxy runs and no change waits, a sign-in through the gate, statistics count, the DDNS jobs ran once.
5. **The way back:** the old tags (0.3.0) **and** the database from the backup. The migrations of 1.0 only add, but `sessions.form_token` is `not null`, so 0.3.0 cannot make a session on the new schema. The database must go back with the images.
