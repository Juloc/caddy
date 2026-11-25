#!/usr/bin/env python3
"""Development only: traffic for the statistics budget (ARCHITECTURE.md, section 6). Everything is made up (example names, documentation addresses).
  loadgen.py lines N [DAYS]      N access-log lines to stdout, spread over the last DAYS days (default 3), in the shape Caddy writes them
  loadgen.py http RPS SECONDS    real requests through the test Caddy (https://app.example.com on 127.0.0.1:18443) at about RPS per second
"""
import json, random, socket, ssl, sys, threading, time

HOSTS = ["app.example.com", "a.example.com", "b.example.com", "c.example.com", "d.example.com"]
TYPES = [("text/html; charset=utf-8", 0.25), ("application/json", 0.35), ("image/png", 0.2), ("text/css", 0.1), ("application/javascript", 0.1)]
STATUS = [(200, 0.86), (304, 0.05), (404, 0.05), (301, 0.02), (500, 0.02)]
UAS = ["Mozilla/5.0 (X11; Linux x86_64) Firefox/130.0", "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0) Safari/605.1", "Googlebot/2.1", "curl/8.5.0", "python-requests/2.31"]

def pick(table, r):
    x = r.random(); acc = 0
    for v, p in table:
        acc += p
        if x <= acc: return v
    return table[-1][0]

def path(r):
    k = r.random()
    if k < 0.3: return "/assets/%s.%s" % (r.choice(["app", "vendor", "logo", "main", "style"]), r.choice(["js", "css", "png", "svg"]))
    if k < 0.7: return "/api/items/%d?token=secret%d" % (r.randrange(20000), r.randrange(10**6))
    if k < 0.95: return "/page/%s" % r.choice(["home", "about", "list", "item", "settings"])
    return "/%s" % r.choice(["", "robots.txt", "favicon.ico", ".env", "wp-login.php"])

def line(r, ts):
    host = r.choice(HOSTS)
    return json.dumps({"level": "info", "ts": round(ts, 3), "logger": "http.log.access.proxy", "msg": "handled request", "request": {
        "remote_ip": "2001:db8::%x" % r.randrange(1, 5000), "remote_port": "50000", "proto": "HTTP/2.0", "method": "GET" if r.random() < 0.9 else "POST",
        "host": host, "uri": path(r), "headers": {"User-Agent": [r.choice(UAS)], "Accept": ["*/*"]}, "tls": {"resumed": False, "version": 772}},
        "bytes_read": 0, "user_id": "", "duration": round(r.expovariate(1 / 0.02), 6), "size": int(r.expovariate(1 / 8000)), "status": pick(STATUS, r),
        "resp_headers": {"Content-Type": [pick(TYPES, r)], "Server": ["Caddy"]}}, separators=(",", ":"))

def lines(n, days):
    r = random.Random(7); now = time.time(); out = sys.stdout; span = days * 86400
    ts = sorted(now - span + r.random() * span for _ in range(n)) if n <= 2_000_000 else None
    for i in range(n):
        out.write(line(r, ts[i]) + "\n")

def http(rps, seconds):
    ctx = ssl.create_default_context(); ctx.check_hostname = False; ctx.verify_mode = ssl.CERT_NONE
    threads = 8; stop = time.time() + seconds; sent = [0]; lock = threading.Lock()
    def worker(i):
        r = random.Random(i); interval = threads / rps; nxt = time.time()
        sock = None
        while time.time() < stop:
            try:
                if sock is None:
                    raw = socket.create_connection(("127.0.0.1", 18443), 5); sock = ctx.wrap_socket(raw, server_hostname="app.example.com")
                p = path(r).replace("token=secret", "t=")
                sock.sendall(("GET %s HTTP/1.1\r\nHost: %s\r\nUser-Agent: %s\r\nConnection: keep-alive\r\n\r\n" % (p, r.choice(["app.example.com"]), r.choice(UAS))).encode())
                buf = b""
                while b"\r\n\r\n" not in buf: buf += sock.recv(65536)
                head, _, body = buf.partition(b"\r\n\r\n")
                n = 0
                for h in head.split(b"\r\n"):
                    if h.lower().startswith(b"content-length:"): n = int(h.split(b":")[1])
                while len(body) < n: body += sock.recv(65536)
                with lock: sent[0] += 1
            except Exception:
                try: sock and sock.close()
                except Exception: pass
                sock = None; time.sleep(0.2)
            nxt += interval; d = nxt - time.time()
            if d > 0: time.sleep(d)
    ts = [threading.Thread(target=worker, args=(i,)) for i in range(threads)]
    for t in ts: t.start()
    for t in ts: t.join()
    print("sent", sent[0], "in", seconds, "s")

if __name__ == "__main__":
    if sys.argv[1] == "lines": lines(int(sys.argv[2]), float(sys.argv[3]) if len(sys.argv) > 3 else 3)
    else: http(float(sys.argv[2]), float(sys.argv[3]))
