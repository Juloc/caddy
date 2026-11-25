package caddyguard

import (
	"net/http/httptest"
	"testing"
	"time"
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
