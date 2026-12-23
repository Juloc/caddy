# Moving the installation to the minimal stack (milestone 8)

For the owner's server, once. **Run on the real installation on 2026-11-28** (0.2.0 → 0.3.0); see "Done" at the end. The old volumes are never changed or removed by these steps: they are read, and stay until you say so.

What changes: the old stack file (init containers, password in a file, six small volumes) becomes `deploy/stack/docker-compose.yml` (three services, four volumes). The new stack has **its own project name `caddy`**, so its volumes are new ones: `caddy_data` (the app's key file and statistics), `caddy_db` (the database), `caddy_caddy` (certificates), `caddy_shared` (admin socket, secret files, access log, guard files). The old ones are `proxy_data`, `proxy_caddy-data` and `proxy_config` (project `proxy`, as `docker volume ls` shows). Check the names first and change `OLD` below if yours differ.

What is **not** copied: Caddy's autosave (`proxy_config`). It names the old paths (`/run/caddy-ui-secrets`, `/var/log/caddy`), so the new Caddy could not start from it. The app applies its live revision again instead (step 6), and that writes the new autosave.

```sh
OLD=proxy            # project name of the old stack (volume proxy_data etc.)
docker volume ls | grep -E " (${OLD}|caddy)_"            # expect proxy_data, proxy_caddy-data, proxy_config and no caddy_* yet
mkdir -p ~/caddy-move && cd ~/caddy-move
```

## 1. Back up (old stack keeps running)

```sh
for v in data caddy-data config; do
  docker run --rm -v ${OLD}_$v:/v:ro -v "$PWD":/b alpine tar czf /b/${OLD}_$v.tgz -C /v .
done
ls -l *.tgz        # data holds postgres/, app/ (secret.key, stats.duckdb, shield/) and db-secret/
```

Keep these files until the old volumes are removed.

## 2. Put the new files in place (nothing starts yet)

Put the new `docker-compose.yml` (tags set to the released version) into a new folder of the stack repository, e.g. `~/stacks/caddy/`. The external network `proxy` exists already. Create the volumes and containers without starting them:

```sh
cd ~/stacks/caddy && docker compose create && docker volume ls | grep ' caddy_'      # four volumes
```

If this says the network `julos-edge` or its address is taken, another stack holds it: the file wants `172.30.89.0/29` with Caddy at `172.30.89.2`.

## 3. Stop the old app and take the data (the old Caddy keeps serving)

```sh
cd <old stack folder>
docker compose stop app                                    # no writes from here on; statistics and changes wait
docker compose exec -T db pg_dump -U app -Fc app > ~/caddy-move/app.dump
ls -l ~/caddy-move/app.dump                                # not empty
```

## 4. Fill the new volumes

```sh
cd ~/stacks/caddy
# the app's folder: key file (without it the stored secrets cannot be read), statistics, shield data; same user 1654 as before
docker run --rm -v ${OLD}_data:/old:ro -v caddy_data:/new alpine sh -c 'cp -a /old/app/. /new/ && ls -ln /new'
# certificates and keys of Caddy: the folder "caddy" of the old data volume (owner 1900)
docker run --rm -v ${OLD}_caddy-data:/old:ro -v caddy_caddy:/new alpine sh -c 'cp -a /old/. /new/ && ls -ln /new'
# the database: start it alone and restore BEFORE the app starts (the app would create empty tables itself)
docker compose up -d db
until docker compose exec -T db pg_isready -U app -d app; do sleep 2; done
docker compose exec -T db pg_restore -U app -d app --no-owner < ~/caddy-move/app.dump
docker compose exec -T db psql -U app -d app -c "select count(*) from routes" -c "select count(*) from revisions"    # the old numbers
```

The database password in the new file is `caddy`; the old one (`db-secret/password`) is not needed any more.

## 5. Start the app and Caddy on a side port (the old Caddy still holds 80 and 443)

A file `trial.yml` next to the new compose file:

```yaml
services:
  caddy:
    ports: !override
      - "127.0.0.1:8443:443"
```

```sh
docker compose -f docker-compose.yml -f trial.yml up -d
docker compose ps                                          # caddy-app healthy, caddy running
docker compose logs caddy-app | tail                       # the migrations ran; no setup code (the accounts came with the dump)
```

## 6. Apply once, look, cut over

The app has no published port. Reach it from the host by its address on the stack's network (an SSH tunnel to the server for a browser):

```sh
IP=$(docker inspect -f '{{(index .NetworkSettings.Networks "caddy_default").IPAddress}}' caddy-caddy-app-1); echo $IP
ssh -L 8080:$IP:8080 <server>      # then http://localhost:8080 in the browser
```

Sign in with your old account (key file and database are the old ones). Übersicht says the new Caddy runs without the wanted configuration: that is right, it is empty. **Anwenden** applies the live revision again (Verlauf shows it; the secret files are made in `shared`). Then, on the server:

```sh
curl -sk --resolve <one of your hosts>:8443:127.0.0.1 https://<one of your hosts>:8443/ -o /dev/null -w '%{http_code}\n'   # as the old answer
docker compose exec caddy-app dotnet Caddy.dll health      # ok
docker compose logs caddy | grep -i error | head           # nothing about certificates or files
```

Cut over (the gap is a few seconds). **Run it detached on the server**: a terminal that reaches the server through this Caddy (a web terminal behind it) drops when the old Caddy stops, and the second command would never run. On 2026-11-28 exactly this left every host offline until the owner started the new stack by hand.

```sh
setsid nohup sh -c 'cd <old stack folder> && docker compose stop caddy; cd ~/stacks/caddy && docker compose up -d' > ~/caddy-move/cutover.log 2>&1 &
```

Without `trial.yml`, Caddy is recreated on 80, 443 and 443/udp and resumes from its autosave. A warning that the network `julos-edge` belongs to the old project is harmless.

Checks as in `docs/SWITCH.md`, "Checks after": every host from outside once, Übersicht "Läuft", Statistik counting, Schutz and the certificate list unchanged. The app is reached from now on through Caddy on its own host.

## The way back (any time before the old volumes are removed)

```sh
cd ~/stacks/caddy && docker compose stop caddy             # releases 80 and 443
cd <old stack folder> && docker compose up -d              # old Caddy and old app, from the untouched old volumes
```

Changes made in the new app after the cut-over are not in the old database. The new stack can stay stopped (`docker compose stop`) or be removed with `docker compose down -v` (that deletes only the four `caddy_*` volumes). The old volumes and `~/caddy-move/*.tgz` stay until you say they can go.

## Tried

On the test stack with made-up data: the new files start from nothing (`docker compose up -d --build`), the app's user is in group 1900 from the image, the volume `shared` takes its owner from either image, the tests and smoke scripts pass (docs/STATE.md). **Not tried:** the copy steps with the real volumes (`pg_restore` of a real dump, key file and statistics from `proxy_data`, certificates from `proxy_caddy-data`), `!override` in `trial.yml` (needs Compose 2.24 or newer; with an older one comment out the `ports:` lines of `caddy` instead), the real network `julos-edge`, HTTP/3 on 443/udp.

## Done (2026-11-28)

The owner's server moved with these steps. Differences from the plan: `trial.yml` also kept Caddy off the networks (`networks: !override [default]`), because the old Caddy still held `172.30.89.2` on `julos-edge`; `proxy.trusted` was set to the new stack's subnet plus `proxy` before the first apply; the live revision was applied once through `/api/proxy/apply` (the app saw no drift against the empty Caddy, so the page offered no button). The cut-over was not run detached and dropped the web terminal, see above. Old containers removed afterwards with `docker compose down` (volumes kept).

After the first restart of the server (2026-11-28) Caddy did not start: JulOS joined `julos-edge` without a fixed address, started first and got `172.30.89.2`, so Caddy's fixed address was taken ("Address already in use"). Fixed in two places: JulOS has the fixed `172.30.89.3` (its stack file in the owner's docker repository), and Caddy's file gives the network `ip_range: 172.30.89.4/30`, so Docker hands out automatic addresses only from `.4`. The range takes effect when the network is created again (it cannot be changed on an existing network). That step was forgotten then and done on 2026-12-23, for `julos-edge` and for `proxy` (docs/LESSONS.md).
