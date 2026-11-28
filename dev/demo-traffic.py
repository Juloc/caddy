#!/usr/bin/env python3
"""Development only: made-up access-log lines for the demo (dev/demo.sh), in the shape Caddy writes them, spread over the last 14 days with a daily and a
weekly rhythm, a few clients per host, bots and scanners, a bad hour for one upstream and one burst of a scanner. Only example names and documentation
addresses. Usage: demo-traffic.py [DAYS] > lines   (the last line is two minutes old; append them to the test Caddy's access log before real requests)."""
import json, math, random, sys, time

EVENTS = len(sys.argv) > 1 and sys.argv[1] == "events"   # "events": the guard's event log (refused requests) instead of the access log
DAYS = 14 if EVENTS or len(sys.argv) < 2 else float(sys.argv[1])
R = random.Random(2026)
NOW = time.time() - 120

# host: (weight, paths [(path, weight)], typical size in bytes, typical duration in seconds)
HOSTS = {
    "photos.example.com":  (20, [("/api/assets/%s/thumbnail", 60), ("/api/albums", 8), ("/", 6), ("/api/timeline/buckets", 12), ("/api/assets/%s/original", 6)], 90000, 0.06),
    "media.example.com":   (16, [("/Videos/%s/stream", 30), ("/Items/%s/Images/Primary", 40), ("/Users/Views", 10), ("/", 5), ("/web/index.html", 5)], 400000, 0.09),
    "home.example.com":    (24, [("/api/websocket", 40), ("/api/states", 25), ("/api/services/light/toggle", 6), ("/lovelace/0", 10), ("/api/history/period", 10)], 3000, 0.03),
    "notes.example.com":   (14, [("/api/notes", 40), ("/api/notes/%s", 30), ("/", 8), ("/api/sync", 20)], 5000, 0.04),
    "git.example.com":     (8, [("/", 10), ("/explore/repos", 8), ("/user/login", 6), ("/%s/home-lab.git/info/refs", 14), ("/%s/dotfiles", 10), ("/api/v1/repos/search", 8)], 14000, 0.12),
    "recipes.example.com": (5, [("/", 15), ("/g/home/r/%s", 40), ("/api/recipes", 20), ("/api/media/recipes/%s/images/min-original.webp", 20)], 30000, 0.07),
    "docs.example.com":    (4, [("/", 10), ("/api/documents/", 30), ("/api/documents/%s/preview/", 40)], 20000, 0.1),
    "status.example.com":  (6, [("/status/home", 70), ("/api/status-page/home", 30)], 9000, 0.03),
    "grafana.example.com": (2, [("/d/home-power/power", 40), ("/api/ds/query", 50), ("/login", 10)], 12000, 0.2),
    "blog.example.org":    (7, [("/", 20), ("/summer-in-the-garden/", 14), ("/rss/", 12), ("/tag/%s/", 10), ("/content/images/%s.jpg", 30), ("/about/", 5)], 45000, 0.08),
    "wiki.example.org":    (2, [("/", 20), ("/wiki/%s", 80)], 18000, 0.09),
    "garden.example.com":  (3, [("/", 40), ("/beds/%s", 30), ("/static/app.js", 15), ("/static/app.css", 15)], 25000, 0.05),
    "trip-2026.example.com": (1, [("/", 50), ("/map", 25), ("/photos/%s", 25)], 60000, 0.06),
    "nas.os.example.com":  (3, [("/webapi/entry.cgi", 70), ("/", 30)], 8000, 0.15),
    "old-blog.example.com": (1, [("/summer-in-the-garden/", 50), ("/", 50)], 0, 0.002),
}
WORDS = ["a1f3", "b72c", "c0de", "d41d", "e5a9", "f00d", "7b3e", "92aa", "3c4d", "58e1", "gardening", "travel", "pasta", "bread", "backup", "router"]
UA_PHONE = ["Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1",
            "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Mobile Safari/537.36"]
UA_DESK = ["Mozilla/5.0 (X11; Linux x86_64; rv:128.0) Gecko/20100101 Firefox/128.0",
           "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36",
           "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15"]
UA_APP = ["okhttp/4.12.0", "Home Assistant/2024.11 (Android 14)", "Jellyfin-Android/2.6.0", "git/2.43.0"]
UA_BOT = ["Mozilla/5.0 (compatible; AhrefsBot/7.0; +http://ahrefs.com/robot/)", "Mozilla/5.0 (compatible; bingbot/2.0; +http://www.bing.com/bingbot.htm)",
          "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", "python-requests/2.31.0", "curl/8.5.0", "Go-http-client/1.1", "zgrab/0.x"]
CT = {"/api": "application/json", ".jpg": "image/jpeg", ".webp": "image/webp", ".js": "application/javascript", ".css": "text/css"}

def ctype(p):
    for k, v in CT.items():
        if k in p: return v
    return "text/html; charset=utf-8"

# people: (address, uas, weight)
def people():
    out = []
    for i in range(1, 9):   out.append(("198.51.100.%d" % (20 + i), UA_PHONE + UA_DESK, 3))        # family at home / mobile, FR in the fixtures
    for i in range(1, 7):   out.append(("203.0.113.%d" % (10 + i), UA_PHONE + UA_APP, 2))          # FR
    for i in range(1, 6):   out.append(("203.0.113.%d" % (140 + i), UA_DESK + UA_PHONE, 2))        # DE
    for i in range(1, 6):   out.append(("2001:db8:a%x::%x" % (i, R.randrange(1, 99)), UA_PHONE + UA_DESK, 2))   # DE, v6
    out.append(("198.51.100.10", UA_DESK, 3))                                                       # the office
    return out
PEOPLE = people()

def hour_weight(t):
    lt = time.localtime(t)
    h = lt.tm_hour + lt.tm_min / 60
    day = 0.35 + 0.65 * math.exp(-((h - 20.5) ** 2) / 12) + 0.45 * math.exp(-((h - 12.5) ** 2) / 6) + 0.25 * math.exp(-((h - 7.5) ** 2) / 3)
    if lt.tm_wday >= 5: day *= 1.35
    return day

def pick(table):
    tot = sum(w for _, w in table); x = R.random() * tot
    for v, w in table:
        x -= w
        if x <= 0: return v
    return table[-1][0]

def entry(ts, client, host, path, ua, status, size, dur, method="GET"):
    return json.dumps({"level": "info", "ts": round(ts, 3), "logger": "http.log.access.proxy", "msg": "handled request", "request": {
        "remote_ip": "172.18.0.1", "client_ip": client, "remote_port": "50000", "proto": "HTTP/2.0", "method": method,
        "host": host, "uri": path, "headers": {"User-Agent": [ua], "Accept": ["*/*"]}, "tls": {"resumed": False, "version": 772}},
        "bytes_read": 0, "user_id": "", "duration": round(dur, 6), "size": size, "status": status,
        "resp_headers": {"Content-Type": [ctype(path)], "Server": ["Caddy"]}}, separators=(",", ":"))

if EVENTS:
    # what the guard module writes for a refused request: a blocked address (403), a rate limit (429), a limiter escalation; two days, busier in the evening
    import datetime
    hosts = ["photos.example.com", "git.example.com", "blog.example.org", "notes.example.com", "home.example.com"]
    out = []
    def ev(ts, kind, ip, host, endpoint, reason, retry):
        out.append((ts, json.dumps({"ts": datetime.datetime.fromtimestamp(ts, datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ"), "kind": kind,
            "severity": "info" if kind == "rate_limit" else "warning", "client_ip": ip, "host": host, "endpoint": endpoint, "reason": reason, "retry_after": retry}, separators=(",", ":"))))
    t = NOW - 2 * 86400
    while t < NOW:
        for _ in range(R.choice([0, 0, 1, 1, 2, 3])):
            ts = t + R.random() * 600
            ip = R.choice(["203.0.113.77", "198.51.100.222", "2001:db8:bad::17", "203.0.113.190"])
            reason = {"203.0.113.77": "Scanner probing /wp-login.php and /.env", "198.51.100.222": "Crawler ignoring robots.txt", "2001:db8:bad::17": "Port scan, many 404 in a minute", "203.0.113.190": "Password guessing against the git login"}[ip]
            ev(ts, "blocked", ip, R.choice(hosts), R.choice(["/.env", "/wp-login.php", "/user/login", "/robots.txt", "/xmlrpc.php"]), reason, R.choice([86400, 172800, 604800]))
        if R.random() < 0.35:
            ip = R.choice(["198.51.100.%d" % R.randrange(150, 158), "203.0.113.%d" % R.randrange(60, 62)])
            for j in range(R.randrange(2, 9)):
                ev(t + R.random() * 600, "rate_limit", ip, R.choice(hosts), R.choice(["/api/assets/thumbnail", "/rss/", "/", "/api/notes"]), "rate limit exceeded", R.choice([5, 10, 30]))
        t += 600
    ev(NOW - 2 * 86400 + 3600 * 5.7, "blocked", "203.0.113.190", "git.example.com", "/user/login", "temporarily blocked after repeated violations", 3600)
    out.sort(key=lambda x: x[0]); sys.stdout.write("\n".join(l for _, l in out) + "\n"); sys.exit(0)

lines = []
def add(*a, **k): lines.append((a[0], entry(*a, **k)))

# ---- regular traffic: one pass per minute with a count that follows the rhythm
hosts = list(HOSTS)
hweights = [(h, HOSTS[h][0]) for h in hosts]
start = NOW - DAYS * 86400
t = start
while t < NOW:
    n = R.gauss(1.6 * hour_weight(t) * (0.8 + 0.4 * ((t - start) / (NOW - start))), 0.8)   # a slow growth over the two weeks
    for _ in range(max(0, int(round(n)))):
        ts = t + R.random() * 60
        host = pick(hweights); w, paths, size, dur = HOSTS[host]
        who = pick([(p, p[2]) for p in PEOPLE]); addr, uas, _ = who
        path = pick(paths); path = path % R.choice(WORDS) if "%s" in path else path
        ua = R.choice(uas) if R.random() > 0.15 else R.choice(UA_APP)
        r = R.random()
        status = 200
        if host == "old-blog.example.com": status = 301
        elif host == "grafana.example.com" and "login" not in path and R.random() < 0.3: status = 302
        elif r < 0.04: status = 304
        elif r < 0.055: status = 404
        elif r < 0.058: status = 500
        elif r < 0.07 and "stream" in path: status = 206
        # one upstream is down for 70 minutes four days ago
        if host == "photos.example.com" and NOW - 4 * 86400 - 3600 < ts < NOW - 4 * 86400 + 3600 * 0.2: status = 502
        d = R.lognormvariate(math.log(dur), 0.7)
        if "stream" in path or "original" in path: d *= 6
        add(ts, addr, host, path, ua, status, int(R.expovariate(1 / max(size, 1))) if status not in (301, 302, 304) else 0, d, "POST" if ("sync" in path or "services" in path or "query" in path) and R.random() < 0.7 else "GET")
    t += 60

# ---- bots and scanners: a steady trickle, plus one burst
SCAN = ["/.env", "/wp-login.php", "/xmlrpc.php", "/.git/config", "/phpmyadmin/", "/admin", "/vendor/phpunit/phpunit/src/Util/PHP/eval-stdin.php", "/actuator/health", "/cgi-bin/luci", "/server-status", "/robots.txt", "/sitemap.xml", "/favicon.ico"]
BOTS = [("198.51.100.%d" % i, UA_BOT[(i * 3) % len(UA_BOT)]) for i in range(150, 158)] + [("203.0.113.%d" % i, "Mozilla/5.0 (compatible; AhrefsBot/7.0; +http://ahrefs.com/robot/)") for i in (60, 61)]
for _ in range(int(DAYS * 90)):
    ts = start + R.random() * (NOW - start)
    addr, ua = R.choice(BOTS)
    host = R.choice(["photos.example.com", "blog.example.org", "git.example.com", "notes.example.com", "mail.example.com", "example.com"])
    p = R.choice(SCAN); status = 404 if host not in ("blog.example.org",) or "wp-" not in p else 404
    add(ts, addr, host, p, ua, status, 19, 0.001)
    if host == "blog.example.org" and R.random() < 0.5: add(ts + 1, addr, host, "/rss/", ua, 200, 8000, 0.05)
# the burst: one address walks the usual paths for a quarter of an hour, three days ago (it was blocked afterwards)
b0 = NOW - 3 * 86400 + 3600 * 2.3
for i in range(420):
    add(b0 + i * 2.1, "203.0.113.77", R.choice(["blog.example.org", "git.example.com", "photos.example.com", "notes.example.com"]), R.choice(SCAN), "zgrab/0.x", 404, 19, 0.0008)
# password guessing against git, two days ago: 401 and then the limiter's 429
g0 = NOW - 2 * 86400 + 3600 * 5.6
for i in range(60):
    add(g0 + i * 4, "203.0.113.190", "git.example.com", "/user/login", "python-requests/2.31.0", 401 if i < 40 else 429, 120, 0.05, "POST")
# countries that are blocked: refused with 403
for _ in range(int(DAYS * 14)):
    ts = start + R.random() * (NOW - start)
    addr = "192.0.2.%d" % R.choice([9, 33, 71, 130, 180, 215])
    add(ts, addr, R.choice(["photos.example.com", "git.example.com", "blog.example.org", "home.example.com"]), R.choice(SCAN[:6] + ["/"]), R.choice(UA_BOT), 403, 33, 0.0006)

lines.sort(key=lambda x: x[0])
sys.stdout.write("\n".join(l for _, l in lines) + "\n")
