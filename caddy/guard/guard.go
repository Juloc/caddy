package caddyguard

import (
	"bufio"
	"encoding/json"
	"fmt"
	"net"
	"net/http"
	"os"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/caddyserver/caddy/v2"
	"github.com/caddyserver/caddy/v2/caddyconfig/caddyfile"
	"github.com/caddyserver/caddy/v2/caddyconfig/httpcaddyfile"
	"github.com/caddyserver/caddy/v2/modules/caddyhttp"
)

func init() {
	caddy.RegisterModule(Guard{})
	httpcaddyfile.RegisterHandlerDirective("caddy_ui_guard", parseCaddyfile)
	httpcaddyfile.RegisterDirectiveOrder("caddy_ui_guard", httpcaddyfile.Before, "redir")
}

// Guard is a lightweight per-client request limiter used by Caddy UI managed routes.
// It also consumes a dynamic blocklist file written atomically by the Caddy UI companion.
type Guard struct {
	Requests      int      `json:"requests,omitempty"`
	Window        string   `json:"window,omitempty"`
	Burst         int      `json:"burst,omitempty"`
	Block         string   `json:"block,omitempty"`
	BlocklistFile string   `json:"blocklist_file,omitempty"`
	EventLog      string   `json:"event_log,omitempty"`
	TrustedProxy  []string `json:"trusted_proxy,omitempty"`
	Allowlist     []string `json:"allowlist,omitempty"`

	mu              sync.Mutex
	windowDuration  time.Duration
	blockDuration   time.Duration
	clients         map[string]*clientState
	trustedNetworks []*net.IPNet
	allowedNetworks []*net.IPNet
	fileBans        map[string]fileBan
	fileAlways      map[string]bool // lines "key|always": the owner's exceptions and signed-in devices, never banned and never limited (Caddy app 1.0)
	fileNoLimit     map[string]bool // lines "key|nolimit": never rate-limited, but the bans still apply (the owner's learned addresses)
	blocklistMTime  time.Time
	lastBlockCheck  time.Time
	eventCooldown   map[string]time.Time
	lastPrune       time.Time
	lastCooldownGC  time.Time
}

// Bounds added by the Caddy UI project (see docs/DECISIONS.md, "The guard module: a small patch"): a flood of fresh addresses must not cost CPU or memory without end.
const (
	maxClients       = 100_000
	maxEventCooldown = 10_000
	pruneEvery       = 30 * time.Second
)

// limiterKey is what a client is counted by: an IPv4 address as it is, an IPv6 address by its /64 (one subscriber holds a whole /64, so a flood of fresh addresses
// inside it is one client). Anything that is not an address is used as it is.
func limiterKey(clientIP string) string {
	ip := net.ParseIP(clientIP)
	if ip == nil || ip.To4() != nil {
		return clientIP
	}
	return ip.Mask(net.CIDRMask(64, 128)).String() + "/64"
}

type clientState struct {
	Tokens       float64
	UpdatedAt    time.Time
	BlockedUntil time.Time
	Violations   int
	LastSeen     time.Time
}

type fileBan struct {
	ExpiresAt time.Time
	Reason    string
}

// CaddyModule returns the Caddy module information.
func (Guard) CaddyModule() caddy.ModuleInfo {
	return caddy.ModuleInfo{
		ID:  "http.handlers.caddy_ui_guard",
		New: func() caddy.Module { return new(Guard) },
	}
}

// Provision prepares runtime-only state.
func (g *Guard) Provision(ctx caddy.Context) error {
	return g.initialize()
}

func (g *Guard) initialize() error {
	if g.Requests <= 0 {
		g.Requests = 300
	}
	if g.Window == "" {
		g.Window = "1m"
	}
	if g.Block == "" {
		g.Block = "15m"
	}
	window, err := time.ParseDuration(g.Window)
	if err != nil || window <= 0 {
		return fmt.Errorf("invalid caddy_ui_guard window %q", g.Window)
	}
	block, err := time.ParseDuration(g.Block)
	if err != nil || block <= 0 {
		return fmt.Errorf("invalid caddy_ui_guard block duration %q", g.Block)
	}
	if g.Burst < 0 {
		return fmt.Errorf("caddy_ui_guard burst cannot be negative")
	}
	trusted, err := parseNetworks(g.TrustedProxy)
	if err != nil {
		return fmt.Errorf("trusted proxy: %w", err)
	}
	allowed, err := parseNetworks(g.Allowlist)
	if err != nil {
		return fmt.Errorf("allowlist: %w", err)
	}
	g.windowDuration = window
	g.blockDuration = block
	g.trustedNetworks = trusted
	g.allowedNetworks = allowed
	g.clients = make(map[string]*clientState)
	g.fileBans = make(map[string]fileBan)
	g.eventCooldown = make(map[string]time.Time)
	return nil
}

// Validate checks the configured limits.
func (g *Guard) Validate() error {
	if g.Requests <= 0 {
		return fmt.Errorf("caddy_ui_guard requests must be greater than zero")
	}
	if g.windowDuration <= 0 || g.blockDuration <= 0 {
		return fmt.Errorf("caddy_ui_guard durations are not initialized")
	}
	return nil
}

// ServeHTTP enforces dynamic bans and a token-bucket limiter before continuing the handler chain.
func (g *Guard) ServeHTTP(w http.ResponseWriter, r *http.Request, next caddyhttp.Handler) error {
	clientIP := g.clientIP(r)
	if clientIP == "" || g.isAllowlisted(clientIP) || g.fileAllowed(clientIP) {
		return next.ServeHTTP(w, r)
	}

	if banned, retry, reason := g.fileBlocked(clientIP); banned {
		g.emitLimited("blocked", "warning", clientIP, r, reason, retry)
		writeBlocked(w, http.StatusForbidden, retry, "block")
		return nil
	}

	if g.fileUnlimited(clientIP) {
		return next.ServeHTTP(w, r)
	}

	allowed, retry, reason := g.rateAllowed(clientIP)
	if !allowed {
		kind := "rate_limit"
		severity := "info"
		if strings.HasPrefix(reason, "temporarily blocked") {
			kind = "blocked"
			severity = "warning"
		}
		g.emitLimited(kind, severity, clientIP, r, reason, retry)
		marker := "rate"
		if kind == "blocked" {
			marker = "block"
		}
		writeBlocked(w, http.StatusTooManyRequests, retry, marker)
		return nil
	}
	return next.ServeHTTP(w, r)
}

// refusedHeader tells which rule refused the request ("rate" or "block"); the access log keeps it and the app counts it.
const refusedHeader = "X-Caddy-Refused"

func writeBlocked(w http.ResponseWriter, status int, retry time.Duration, marker string) {
	seconds := int(retry.Round(time.Second).Seconds())
	if seconds < 1 {
		seconds = 1
	}
	w.Header().Set("Retry-After", strconv.Itoa(seconds))
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set(refusedHeader, marker)
	http.Error(w, http.StatusText(status), status)
}

func (g *Guard) rateAllowed(clientIP string) (bool, time.Duration, string) {
	now := time.Now()
	g.mu.Lock()
	defer g.mu.Unlock()

	key := limiterKey(clientIP)
	state := g.clients[key]
	capacity := float64(g.Requests + g.Burst)
	if state == nil {
		if len(g.clients) >= maxClients {
			g.pruneClientsLocked(now)
			if len(g.clients) >= maxClients {
				return true, 0, "" // the table is full of live clients: this one is not tracked (memory stays bounded)
			}
		}
		state = &clientState{Tokens: capacity, UpdatedAt: now, LastSeen: now}
		g.clients[key] = state
	}
	if state.BlockedUntil.After(now) {
		return false, time.Until(state.BlockedUntil), "temporarily blocked after repeated rate-limit violations"
	}

	elapsed := now.Sub(state.UpdatedAt).Seconds()
	refillPerSecond := float64(g.Requests) / g.windowDuration.Seconds()
	state.Tokens += elapsed * refillPerSecond
	if state.Tokens > capacity {
		state.Tokens = capacity
	}
	state.UpdatedAt = now
	state.LastSeen = now

	if state.Tokens >= 1 {
		state.Tokens--
		if state.Violations > 0 && elapsed >= g.windowDuration.Seconds() {
			state.Violations--
		}
		g.pruneClientsLocked(now)
		return true, 0, ""
	}

	state.Violations++
	retry := time.Duration(float64(time.Second) / refillPerSecond)
	if retry < time.Second {
		retry = time.Second
	}
	if state.Violations >= 3 {
		block := g.blockDuration
		if state.Violations >= 10 && block < 24*time.Hour {
			block = 24 * time.Hour
		} else if state.Violations >= 6 && block < time.Hour {
			block = time.Hour
		}
		state.BlockedUntil = now.Add(block)
		return false, block, "temporarily blocked after repeated rate-limit violations"
	}
	return false, retry, "request rate exceeded"
}

// pruneClientsLocked forgets idle clients. It runs at most every pruneEvery (not on every request: a full table used to be walked under the one mutex per request),
// and a forced call from the cap is also limited to once a second.
func (g *Guard) pruneClientsLocked(now time.Time) {
	min := pruneEvery
	if len(g.clients) >= maxClients {
		min = time.Second
	}
	if now.Sub(g.lastPrune) < min {
		return
	}
	g.lastPrune = now
	cutoff := now.Add(-2 * g.windowDuration)
	for key, value := range g.clients {
		if value.LastSeen.Before(cutoff) && value.BlockedUntil.Before(now) {
			delete(g.clients, key)
		}
	}
}

func (g *Guard) fileBlocked(clientIP string) (bool, time.Duration, string) {
	g.refreshBlocklist()
	g.mu.Lock()
	defer g.mu.Unlock()
	key := clientIP
	ban, ok := g.fileBans[key]
	if !ok {
		key = limiterKey(clientIP) // a line may name a whole IPv6 /64 ("2001:db8:0:1::/64")
		ban, ok = g.fileBans[key]
	}
	if !ok {
		return false, 0, ""
	}
	if !ban.ExpiresAt.After(time.Now()) {
		delete(g.fileBans, key)
		return false, 0, ""
	}
	return true, time.Until(ban.ExpiresAt), ban.Reason
}

// fileAllowed: the file names this address (or its IPv6 /64) with "always". It is asked before the bans and the limiter, so an exception also ends a running restriction.
func (g *Guard) fileAllowed(clientIP string) bool {
	g.refreshBlocklist()
	g.mu.Lock()
	defer g.mu.Unlock()
	return g.fileAlways[clientIP] || g.fileAlways[limiterKey(clientIP)]
}

// fileUnlimited: the file names this address (or its IPv6 /64) with "nolimit". It is asked after the bans and before the limiter: such an address can be banned but is never slowed.
func (g *Guard) fileUnlimited(clientIP string) bool {
	g.refreshBlocklist()
	g.mu.Lock()
	defer g.mu.Unlock()
	return g.fileNoLimit[clientIP] || g.fileNoLimit[limiterKey(clientIP)]
}

func (g *Guard) refreshBlocklist() {
	if g.BlocklistFile == "" {
		return
	}
	now := time.Now()
	g.mu.Lock()
	if now.Sub(g.lastBlockCheck) < 2*time.Second {
		g.mu.Unlock()
		return
	}
	g.lastBlockCheck = now
	g.mu.Unlock()

	info, err := os.Stat(g.BlocklistFile)
	if err != nil {
		if os.IsNotExist(err) {
			g.mu.Lock()
			g.fileBans = make(map[string]fileBan)
			g.fileAlways = make(map[string]bool)
			g.fileNoLimit = make(map[string]bool)
			g.blocklistMTime = time.Time{}
			g.mu.Unlock()
		}
		return
	}
	g.mu.Lock()
	if info.ModTime().Equal(g.blocklistMTime) {
		g.mu.Unlock()
		return
	}
	g.mu.Unlock()

	file, err := os.Open(g.BlocklistFile)
	if err != nil {
		return
	}
	defer file.Close()
	bans := make(map[string]fileBan)
	always := make(map[string]bool)
	noLimit := make(map[string]bool)
	scanner := bufio.NewScanner(file)
	for scanner.Scan() {
		parts := strings.SplitN(scanner.Text(), "|", 3)
		if len(parts) < 2 || !validBanKey(strings.TrimSpace(parts[0])) {
			continue
		}
		if strings.TrimSpace(parts[1]) == "always" {
			always[strings.TrimSpace(parts[0])] = true
			continue
		}
		if strings.TrimSpace(parts[1]) == "nolimit" {
			noLimit[strings.TrimSpace(parts[0])] = true
			continue
		}
		expires, err := time.Parse(time.RFC3339Nano, strings.TrimSpace(parts[1]))
		if err != nil || !expires.After(now) {
			continue
		}
		reason := "blocked by Caddy UI security policy"
		if len(parts) == 3 && strings.TrimSpace(parts[2]) != "" {
			reason = strings.TrimSpace(parts[2])
		}
		bans[strings.TrimSpace(parts[0])] = fileBan{ExpiresAt: expires, Reason: reason}
	}
	g.mu.Lock()
	g.fileBans = bans
	g.fileAlways = always
	g.fileNoLimit = noLimit
	g.blocklistMTime = info.ModTime()
	g.mu.Unlock()
}

// validBanKey: an address, or an IPv6 network written with a /64 prefix exactly.
func validBanKey(value string) bool {
	if net.ParseIP(value) != nil {
		return true
	}
	ip, network, err := net.ParseCIDR(value)
	if err != nil || ip.To4() != nil {
		return false
	}
	ones, _ := network.Mask.Size()
	return ones == 64 && network.IP.String()+"/64" == value
}

func (g *Guard) clientIP(r *http.Request) string {
	peer := r.RemoteAddr
	if host, _, err := net.SplitHostPort(peer); err == nil {
		peer = host
	}
	peerIP := net.ParseIP(peer)
	if peerIP == nil || !ipInNetworks(peerIP, g.trustedNetworks) {
		return peer
	}

	// every line of the header counts, as one list in their order
	forwarded := strings.Split(strings.Join(r.Header.Values("X-Forwarded-For"), ","), ",")
	for index := len(forwarded) - 1; index >= 0; index-- {
		candidate := strings.TrimSpace(forwarded[index])
		ip := net.ParseIP(candidate)
		if ip == nil {
			continue
		}
		if !ipInNetworks(ip, g.trustedNetworks) {
			return ip.String()
		}
	}
	if realIP := net.ParseIP(strings.TrimSpace(r.Header.Get("X-Real-IP"))); realIP != nil {
		return realIP.String()
	}
	return peer
}

func (g *Guard) isAllowlisted(clientIP string) bool {
	ip := net.ParseIP(clientIP)
	return ip != nil && ipInNetworks(ip, g.allowedNetworks)
}

func parseNetworks(values []string) ([]*net.IPNet, error) {
	result := make([]*net.IPNet, 0, len(values))
	for _, value := range values {
		value = strings.TrimSpace(value)
		if value == "" {
			continue
		}
		if !strings.Contains(value, "/") {
			ip := net.ParseIP(value)
			if ip == nil {
				return nil, fmt.Errorf("invalid IP or network %q", value)
			}
			bits := 128
			if ip.To4() != nil {
				bits = 32
			}
			value = fmt.Sprintf("%s/%d", value, bits)
		}
		_, network, err := net.ParseCIDR(value)
		if err != nil {
			return nil, fmt.Errorf("invalid network %q", value)
		}
		result = append(result, network)
	}
	return result, nil
}

func ipInNetworks(ip net.IP, networks []*net.IPNet) bool {
	for _, network := range networks {
		if network.Contains(ip) {
			return true
		}
	}
	return false
}

func (g *Guard) emitLimited(kind, severity, clientIP string, r *http.Request, reason string, retry time.Duration) {
	if g.EventLog == "" {
		return
	}
	key := kind + ":" + limiterKey(clientIP)
	now := time.Now()
	g.mu.Lock()
	if now.Sub(g.lastCooldownGC) >= pruneEvery {
		g.lastCooldownGC = now
		for k, t := range g.eventCooldown {
			if now.Sub(t) >= 30*time.Second {
				delete(g.eventCooldown, k)
			}
		}
	}
	last := g.eventCooldown[key]
	if now.Sub(last) < 30*time.Second || len(g.eventCooldown) >= maxEventCooldown {
		g.mu.Unlock()
		return
	}
	g.eventCooldown[key] = now
	g.mu.Unlock()

	entry := map[string]any{
		"ts":        now.UTC().Format(time.RFC3339Nano),
		"kind":      kind,
		"severity":  severity,
		"client_ip": clientIP,
		"host":      r.Host,
		"endpoint": strings.Map(func(c rune) rune {
			if c < 0x20 || c == 0x7f {
				return -1
			}
			return c
		}, r.URL.Path), // no control character in a logged text
		"reason":      reason,
		"retry_after": int(retry.Round(time.Second).Seconds()),
	}
	payload, err := json.Marshal(entry)
	if err != nil {
		return
	}
	file, err := os.OpenFile(g.EventLog, os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o600)
	if err != nil {
		return
	}
	defer file.Close()
	_, _ = file.Write(append(payload, '\n'))
}

// UnmarshalCaddyfile implements caddyfile.Unmarshaler.
//
//	caddy_ui_guard {
//	    requests 300
//	    window 1m
//	    burst 60
//	    block 15m
//	    blocklist_file /etc/caddy/security-blocklist.txt
//	    event_log /run/caddy/guard/events.json
//	    trusted_proxy 10.0.0.0/8
//	    allowlist 192.168.0.0/16
//	}
func (g *Guard) UnmarshalCaddyfile(d *caddyfile.Dispenser) error {
	d.Next()
	for nesting := d.Nesting(); d.NextBlock(nesting); {
		key := d.Val()
		if !d.NextArg() {
			return d.ArgErr()
		}
		value := d.Val()
		switch key {
		case "requests":
			parsed, err := strconv.Atoi(value)
			if err != nil || parsed <= 0 {
				return d.Errf("requests must be a positive integer")
			}
			g.Requests = parsed
		case "window":
			g.Window = value
		case "burst":
			parsed, err := strconv.Atoi(value)
			if err != nil || parsed < 0 {
				return d.Errf("burst must be a non-negative integer")
			}
			g.Burst = parsed
		case "block":
			g.Block = value
		case "blocklist_file":
			g.BlocklistFile = value
		case "event_log":
			g.EventLog = value
		case "trusted_proxy":
			g.TrustedProxy = append(g.TrustedProxy, value)
		case "allowlist":
			g.Allowlist = append(g.Allowlist, value)
		default:
			return d.Errf("unknown caddy_ui_guard option %q", key)
		}
		if d.NextArg() {
			return d.ArgErr()
		}
	}
	return nil
}

func parseCaddyfile(h httpcaddyfile.Helper) (caddyhttp.MiddlewareHandler, error) {
	var guard Guard
	if err := guard.UnmarshalCaddyfile(h.Dispenser); err != nil {
		return nil, err
	}
	return &guard, nil
}

var (
	_ caddy.Module                = (*Guard)(nil)
	_ caddy.Provisioner           = (*Guard)(nil)
	_ caddy.Validator             = (*Guard)(nil)
	_ caddyhttp.MiddlewareHandler = (*Guard)(nil)
	_ caddyfile.Unmarshaler       = (*Guard)(nil)
)
