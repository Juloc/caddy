// Package caddyappdns is the DNS challenge provider "caddyapp": it sets and removes the TXT record of an ACME DNS-01
// challenge by asking caddy-app, which owns the provider keys and writes every provider once (ARCHITECTURE.md, section 5).
// The proxy holds no key for such a provider: it holds one token, a file the app writes, read at every call and never logged.
package caddyappdns

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"time"

	"github.com/caddyserver/caddy/v2"
	"github.com/caddyserver/caddy/v2/caddyconfig/caddyfile"
	"github.com/libdns/libdns"
)

const (
	defaultEndpoint        = "http://caddy-app:8080/api/acme/dns"
	defaultSecretDirectory = "/run/caddy/secrets"
	defaultTokenFile       = "ACME_DNS_TOKEN"
	callTimeout            = 30 * time.Second
	maxAnswer              = 2048
	maxToken               = 512
)

func init() {
	caddy.RegisterModule(Provider{})
}

// Provider implements Caddy's dns.providers.caddyapp module. It only implements the libdns methods needed for
// ACME DNS-01: append TXT records and delete TXT records; both are one call to the app.
type Provider struct {
	// Endpoint is the app's internal address of the door; default http://caddy-app:8080/api/acme/dns.
	Endpoint string `json:"endpoint,omitempty"`
	// SecretDirectory is the folder the app shares with the proxy; default /run/caddy/secrets.
	SecretDirectory string `json:"secret_directory,omitempty"`
	// TokenFile is the name (not a path) of the file in SecretDirectory that holds the bearer token; default ACME_DNS_TOKEN.
	TokenFile string `json:"token_file,omitempty"`

	client *http.Client
}

func (Provider) CaddyModule() caddy.ModuleInfo {
	return caddy.ModuleInfo{
		ID:  "dns.providers.caddyapp",
		New: func() caddy.Module { return new(Provider) },
	}
}

func (p *Provider) Provision(ctx caddy.Context) error {
	replacer := caddy.NewReplacer()
	p.Endpoint = replacer.ReplaceAll(p.Endpoint, "")
	p.SecretDirectory = replacer.ReplaceAll(p.SecretDirectory, "")
	p.TokenFile = replacer.ReplaceAll(p.TokenFile, "")
	if p.Endpoint == "" {
		p.Endpoint = defaultEndpoint
	}
	if p.SecretDirectory == "" {
		p.SecretDirectory = defaultSecretDirectory
	}
	if p.TokenFile == "" {
		p.TokenFile = defaultTokenFile
	}
	return p.Validate()
}

func (p Provider) Validate() error {
	u, err := url.Parse(p.Endpoint)
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || u.Host == "" {
		return errors.New("caddyapp DNS provider: endpoint must be an http or https address")
	}
	if u.User != nil {
		return errors.New("caddyapp DNS provider: endpoint must not carry credentials")
	}
	if !filepath.IsAbs(p.SecretDirectory) {
		return errors.New("caddyapp DNS provider: secret_directory must be absolute")
	}
	if p.TokenFile == "" || p.TokenFile != filepath.Base(p.TokenFile) || p.TokenFile == "." || p.TokenFile == ".." {
		return errors.New("caddyapp DNS provider: token_file must be a file name, not a path")
	}
	return nil
}

func (p *Provider) UnmarshalCaddyfile(d *caddyfile.Dispenser) error {
	d.Next()
	for nesting := d.Nesting(); d.NextBlock(nesting); {
		key := d.Val()
		if !d.NextArg() {
			return d.ArgErr()
		}
		value := d.Val()
		switch key {
		case "endpoint":
			p.Endpoint = value
		case "secret_directory":
			p.SecretDirectory = value
		case "token_file":
			p.TokenFile = value
		default:
			return d.Errf("unknown caddyapp DNS provider option %q", key)
		}
		if d.NextArg() {
			return d.ArgErr()
		}
	}
	return nil
}

// body is what the app is told: the full name of the record, its type and its value.
type body struct {
	Name  string `json:"name"`
	Type  string `json:"type"`
	Value string `json:"value"`
}

// AppendRecords sets the TXT records through the app. The records set before a failure are returned with the error.
func (p *Provider) AppendRecords(ctx context.Context, zone string, records []libdns.Record) ([]libdns.Record, error) {
	return p.each(ctx, http.MethodPost, zone, records)
}

// DeleteRecords removes the TXT records through the app (the app removes only a value it set itself).
func (p *Provider) DeleteRecords(ctx context.Context, zone string, records []libdns.Record) ([]libdns.Record, error) {
	return p.each(ctx, http.MethodDelete, zone, records)
}

func (p *Provider) each(ctx context.Context, method string, zone string, records []libdns.Record) ([]libdns.Record, error) {
	done := []libdns.Record{}
	for _, record := range records {
		rr := record.RR()
		if !strings.EqualFold(rr.Type, "TXT") {
			return done, fmt.Errorf("caddyapp provider only supports TXT records for ACME, got %s", rr.Type)
		}
		name := strings.TrimSuffix(libdns.AbsoluteName(rr.Name, zone), ".")
		if err := p.call(ctx, method, body{Name: name, Type: "TXT", Value: rr.Data}); err != nil {
			return done, err
		}
		done = append(done, record)
	}
	return done, nil
}

// token reads the bearer token from its file. It is read at every call (the app makes a new one at every start) and never kept or logged.
func (p *Provider) token() (string, error) {
	path := filepath.Join(p.SecretDirectory, p.TokenFile)
	value, err := os.ReadFile(path)
	if err != nil {
		return "", fmt.Errorf("caddyapp provider: the token file cannot be read: %w", err)
	}
	token := strings.TrimSpace(string(value))
	if token == "" || len(token) > maxToken {
		return "", errors.New("caddyapp provider: the token file is empty or not a token")
	}
	return token, nil
}

func (p *Provider) httpClient() *http.Client {
	if p.client != nil {
		return p.client
	}
	return &http.Client{
		Timeout: callTimeout,
		// a redirect would carry the token to wherever it points: never followed
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
	}
}

func (p *Provider) call(ctx context.Context, method string, b body) error {
	token, err := p.token()
	if err != nil {
		return err
	}
	payload, err := json.Marshal(b)
	if err != nil {
		return err
	}
	req, err := http.NewRequestWithContext(ctx, method, p.Endpoint, bytes.NewReader(payload))
	if err != nil {
		return err
	}
	req.Header.Set("Authorization", "Bearer "+token)
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("User-Agent", "caddy-appdns/1")

	res, err := p.httpClient().Do(req)
	if err != nil {
		// the error of the client names the address, never a header
		return fmt.Errorf("caddyapp %s %s: %w", method, b.Name, err)
	}
	defer res.Body.Close()
	answer, _ := io.ReadAll(io.LimitReader(res.Body, maxAnswer))
	if res.StatusCode < 200 || res.StatusCode >= 300 {
		return fmt.Errorf("caddyapp %s %s: HTTP %d: %s", method, b.Name, res.StatusCode, strings.TrimSpace(string(answer)))
	}
	return nil
}

var (
	_ caddy.Module          = (*Provider)(nil)
	_ caddy.Provisioner     = (*Provider)(nil)
	_ caddy.Validator       = (*Provider)(nil)
	_ caddyfile.Unmarshaler = (*Provider)(nil)
	_ libdns.RecordAppender = (*Provider)(nil)
	_ libdns.RecordDeleter  = (*Provider)(nil)
)
