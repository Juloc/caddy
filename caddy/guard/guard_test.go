package caddyguard

import (
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/caddyserver/caddy/v2/modules/caddyhttp"
)

func TestGuardRateLimitAndTemporaryRestriction(t *testing.T) {
	guard := &Guard{Requests: 2, Window: "1m", Burst: 0, Block: "15m"}
	if err := guard.initialize(); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	if err := guard.Validate(); err != nil {
		t.Fatalf("validate: %v", err)
	}

	if allowed, _, _ := guard.rateAllowed("203.0.113.10"); !allowed {
		t.Fatal("first request should be allowed")
	}
	if allowed, _, _ := guard.rateAllowed("203.0.113.10"); !allowed {
		t.Fatal("second request should be allowed")
	}
	for index := 0; index < 2; index++ {
		if allowed, _, _ := guard.rateAllowed("203.0.113.10"); allowed {
			t.Fatal("request above the token bucket should be limited")
		}
	}
	allowed, retry, reason := guard.rateAllowed("203.0.113.10")
	if allowed {
		t.Fatal("repeated violations should create a temporary restriction")
	}
	if retry < 14*time.Minute {
		t.Fatalf("expected temporary restriction, got retry %v", retry)
	}
	if reason == "" {
		t.Fatal("restriction should include a reason")
	}
}

func TestGuardDoesNotTrustForwardedHeadersByDefault(t *testing.T) {
	guard := &Guard{Requests: 10, Window: "1m", Block: "15m"}
	if err := guard.initialize(); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	request := httptest.NewRequest("GET", "https://example.com/", nil)
	request.RemoteAddr = "10.1.2.3:4567"
	request.Header.Set("X-Forwarded-For", "203.0.113.99")
	if got := guard.clientIP(request); got != "10.1.2.3" {
		t.Fatalf("untrusted proxy header used: got %q", got)
	}
}

func TestGuardUsesForwardedClientOnlyFromConfiguredProxy(t *testing.T) {
	guard := &Guard{Requests: 10, Window: "1m", Block: "15m", TrustedProxy: []string{"10.1.2.3/32"}}
	if err := guard.initialize(); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	request := httptest.NewRequest("GET", "https://example.com/", nil)
	request.RemoteAddr = "10.1.2.3:4567"
	request.Header.Set("X-Forwarded-For", "203.0.113.99")
	if got := guard.clientIP(request); got != "203.0.113.99" {
		t.Fatalf("trusted proxy client not resolved: got %q", got)
	}
}

func TestGuardCountsAnIPv6SubnetAsOneClientAndBoundsItsTables(t *testing.T) {
	guard := &Guard{Requests: 2, Window: "1m", Burst: 0, Block: "15m"}
	if err := guard.initialize(); err != nil {
		t.Fatal(err)
	}
	// three fresh addresses of one /64 share one bucket
	guard.rateAllowed("2001:db8:0:1::1")
	guard.rateAllowed("2001:db8:0:1::2")
	if allowed, _, _ := guard.rateAllowed("2001:db8:0:1::ffff"); allowed {
		t.Fatal("addresses of one /64 must share the limiter")
	}
	if len(guard.clients) != 1 {
		t.Fatalf("one /64 is one client, got %d", len(guard.clients))
	}
	// the table never grows past its cap: a new client is let through untracked
	guard2 := &Guard{Requests: 2, Window: "1m", Burst: 0, Block: "15m"}
	_ = guard2.initialize()
	for i := 0; i < maxClients+50; i++ {
		guard2.rateAllowed(time.Unix(int64(i), 0).UTC().Format("2006-01-02T15:04:05") + "-" + string(rune('a'+i%26)))
	}
	if len(guard2.clients) > maxClients {
		t.Fatalf("table grew past the cap: %d", len(guard2.clients))
	}
}

func TestGuardPrunesOnATimerNotPerRequest(t *testing.T) {
	guard := &Guard{Requests: 100, Window: "1s", Burst: 0, Block: "15m"}
	_ = guard.initialize()
	old := time.Now().Add(-time.Hour)
	for i := 0; i < 20_000; i++ {
		guard.clients[time.Unix(int64(i), 0).String()] = &clientState{LastSeen: old, UpdatedAt: old}
	}
	guard.lastPrune = time.Now() // just pruned: a request must not walk the table again
	guard.rateAllowed("203.0.113.1")
	if len(guard.clients) < 20_000 {
		t.Fatal("the table was walked on a request although it was pruned a moment ago")
	}
	guard.lastPrune = time.Now().Add(-time.Minute)
	guard.rateAllowed("203.0.113.1")
	if len(guard.clients) > 10 {
		t.Fatalf("idle clients were not forgotten: %d", len(guard.clients))
	}
}

func TestGuardBlocklistLineMayNameAWholeIPv6Subnet(t *testing.T) {
	if !validBanKey("203.0.113.5") || !validBanKey("2001:db8:0:1::/64") || validBanKey("2001:db8::/48") || validBanKey("203.0.113.0/24") || validBanKey("2001:db8:0:1::5/64") {
		t.Fatal("only addresses and exact /64 networks are ban keys")
	}
	if limiterKey("2001:db8:0:1:aaaa::7") != "2001:db8:0:1::/64" || limiterKey("203.0.113.5") != "203.0.113.5" {
		t.Fatal("limiter key")
	}
}

func TestGuardFileAlwaysLinesAreNeverBannedNorLimited(t *testing.T) {
	file := filepath.Join(t.TempDir(), "blocklist.txt")
	until := time.Now().Add(time.Hour).UTC().Format(time.RFC3339Nano)
	text := "203.0.113.7|" + until + "|noisy\n203.0.113.8|always\n2001:db8:0:1::/64|always\n203.0.113.8|" + until + "|also banned\n"
	if err := os.WriteFile(file, []byte(text), 0o600); err != nil {
		t.Fatal(err)
	}
	guard := &Guard{Requests: 2, Window: "1m", Burst: 0, Block: "15m", BlocklistFile: file}
	if err := guard.initialize(); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	if !guard.fileAllowed("203.0.113.8") || !guard.fileAllowed("2001:db8:0:1:aaaa::7") || guard.fileAllowed("203.0.113.7") || guard.fileAllowed("2001:db8:0:2::1") {
		t.Fatal("only the always lines (and a whole /64) are let through")
	}
	if banned, _, _ := guard.fileBlocked("203.0.113.7"); !banned {
		t.Fatal("an ordinary line still bans")
	}
	next := caddyhttp.HandlerFunc(func(w http.ResponseWriter, r *http.Request) error { return nil })
	for index := 0; index < 10; index++ {
		w := httptest.NewRecorder()
		r := httptest.NewRequest("GET", "http://example.com/", nil)
		r.RemoteAddr = "203.0.113.8:1234"
		if err := guard.ServeHTTP(w, r, next); err != nil || w.Code != 200 {
			t.Fatalf("request %d of an always address was refused: %d", index, w.Code)
		}
	}
}

// A "nolimit" line is never slowed but can still be banned: a line with a time for the same address bans it.
func TestGuardFileNoLimitLinesAreNeverLimitedButCanBeBanned(t *testing.T) {
	file := filepath.Join(t.TempDir(), "blocklist.txt")
	until := time.Now().Add(time.Hour).UTC().Format(time.RFC3339Nano)
	text := "203.0.113.20|nolimit\n203.0.113.21|nolimit\n203.0.113.21|" + until + "|banned by hand\n2001:db8:0:5::/64|nolimit\n"
	if err := os.WriteFile(file, []byte(text), 0o600); err != nil {
		t.Fatal(err)
	}
	guard := &Guard{Requests: 2, Window: "1m", Burst: 0, Block: "15m", BlocklistFile: file}
	if err := guard.initialize(); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	if !guard.fileUnlimited("203.0.113.20") || !guard.fileUnlimited("2001:db8:0:5:1::9") || guard.fileUnlimited("203.0.113.22") {
		t.Fatal("only the nolimit lines (and a whole /64) are unlimited")
	}
	if guard.fileAllowed("203.0.113.20") {
		t.Fatal("nolimit is not always: the bans still apply")
	}
	next := caddyhttp.HandlerFunc(func(w http.ResponseWriter, r *http.Request) error { return nil })
	for index := 0; index < 10; index++ {
		w := httptest.NewRecorder()
		r := httptest.NewRequest("GET", "http://example.com/", nil)
		r.RemoteAddr = "203.0.113.20:1234"
		if err := guard.ServeHTTP(w, r, next); err != nil || w.Code != 200 {
			t.Fatalf("request %d of a nolimit address was refused: %d", index, w.Code)
		}
	}
	w := httptest.NewRecorder()
	r := httptest.NewRequest("GET", "http://example.com/", nil)
	r.RemoteAddr = "203.0.113.21:1234"
	if err := guard.ServeHTTP(w, r, next); err != nil || w.Code != 403 {
		t.Fatalf("a banned nolimit address must be refused with 403, got %d", w.Code)
	}
}

// Every refusal says which rule refused: "rate" for the limiter, "block" for the block file and for a temporary block after repeated violations.
func TestGuardMarksEveryRefusalWithItsRule(t *testing.T) {
	file := filepath.Join(t.TempDir(), "blocklist.txt")
	until := time.Now().Add(time.Hour).UTC().Format(time.RFC3339Nano)
	if err := os.WriteFile(file, []byte("203.0.113.7|"+until+"|noisy\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	guard := &Guard{Requests: 1, Window: "1m", Burst: 0, Block: "15m", BlocklistFile: file}
	if err := guard.initialize(); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	next := caddyhttp.HandlerFunc(func(w http.ResponseWriter, r *http.Request) error { return nil })
	ask := func(ip string) *httptest.ResponseRecorder {
		w := httptest.NewRecorder()
		r := httptest.NewRequest("GET", "http://example.com/", nil)
		r.RemoteAddr = ip + ":1234"
		if err := guard.ServeHTTP(w, r, next); err != nil {
			t.Fatal(err)
		}
		return w
	}
	if w := ask("203.0.113.7"); w.Code != 403 || w.Header().Get("X-Caddy-Refused") != "block" {
		t.Fatalf("block file: got %d %q", w.Code, w.Header().Get("X-Caddy-Refused"))
	}
	if w := ask("203.0.113.20"); w.Code != 200 || w.Header().Get("X-Caddy-Refused") != "" {
		t.Fatalf("an allowed request carries no marker: got %d %q", w.Code, w.Header().Get("X-Caddy-Refused"))
	}
	if w := ask("203.0.113.20"); w.Code != 429 || w.Header().Get("X-Caddy-Refused") != "rate" {
		t.Fatalf("rate limit: got %d %q", w.Code, w.Header().Get("X-Caddy-Refused"))
	}
	var last *httptest.ResponseRecorder
	for i := 0; i < 5; i++ {
		last = ask("203.0.113.20")
	}
	if last.Header().Get("X-Caddy-Refused") != "block" {
		t.Fatalf("a temporary block after repeated violations is a block: got %q", last.Header().Get("X-Caddy-Refused"))
	}
}

// A front proxy may add a line of its own instead of extending the one that is there: the lines are one list, in their order.
func TestGuardReadsEveryForwardedLine(t *testing.T) {
	guard := &Guard{Requests: 10, Window: "1m", Block: "15m", TrustedProxy: []string{"192.0.2.10/32", "192.0.2.11/32"}}
	if err := guard.initialize(); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	for _, c := range []struct {
		lines []string
		want  string
	}{
		{[]string{"203.0.113.99", "198.51.100.7"}, "198.51.100.7"},
		{[]string{"203.0.113.99, 198.51.100.7", "192.0.2.11"}, "198.51.100.7"},
		{[]string{"198.51.100.7", "192.0.2.11"}, "198.51.100.7"},
	} {
		request := httptest.NewRequest("GET", "https://example.com/", nil)
		request.RemoteAddr = "192.0.2.10:4567"
		for _, line := range c.lines {
			request.Header.Add("X-Forwarded-For", line)
		}
		if got := guard.clientIP(request); got != c.want {
			t.Fatalf("lines %q: got %q, want %q", c.lines, got, c.want)
		}
	}
}
