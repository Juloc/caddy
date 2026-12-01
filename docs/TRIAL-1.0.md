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

## Phase 2: the update (OWNER: yes to the release, yes to the update)

1. **Release** Caddy 1.0.0: `dev` into `main`, tag, the two images, a GitHub Release with notes.
2. **Backup right before:** a `pg_dump` of the live database and copies of the volumes `data` and `caddy`, kept until the owner says the update is fine.
3. **The update:** the two image tags in the stack file of the owner's stack repository, deployed by Dockhand. Run detached, never from a terminal whose connection goes through this Caddy.
4. **Checks after:** every host answers as before (the compare of phase 1 against the live proxy), the overview says the proxy runs and no change waits, a sign-in through the gate, statistics count, the DDNS jobs ran once.
5. **The way back:** the old tags (0.3.0) **and** the database from the backup. The migrations of 1.0 only add, but `sessions.form_token` is `not null`, so 0.3.0 cannot make a session on the new schema. The database must go back with the images.
