package caddyappdns

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/caddyserver/caddy/v2"
	"github.com/libdns/libdns"
)

const madeUpToken = "made-up-token-0123456789abcdef"

type seen struct {
	Method string
	Auth   string
	Type   string
	Body   body
}

// server answers every call with status and keeps what it saw.
func server(t *testing.T, status int, answer string) (*httptest.Server, *[]seen, *sync.Mutex) {
	t.Helper()
	var mu sync.Mutex
	var calls []seen
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		var b body
		_ = json.NewDecoder(r.Body).Decode(&b)
		mu.Lock()
		calls = append(calls, seen{Method: r.Method, Auth: r.Header.Get("Authorization"), Type: r.Header.Get("Content-Type"), Body: b})
		mu.Unlock()
		w.WriteHeader(status)
		_, _ = w.Write([]byte(answer))
	}))
	t.Cleanup(srv.Close)
	return srv, &calls, &mu
}

func provider(t *testing.T, endpoint string) *Provider {
	t.Helper()
	dir := t.TempDir()
	if err := os.WriteFile(filepath.Join(dir, defaultTokenFile), []byte(madeUpToken+"\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	p := &Provider{Endpoint: endpoint, SecretDirectory: dir, TokenFile: defaultTokenFile}
	if err := p.Validate(); err != nil {
		t.Fatal(err)
	}
	return p
}

func txt(name, value string) libdns.Record {
	return libdns.TXT{Name: name, Text: value, TTL: time.Minute}
}

func TestAppendSendsPostWithBearerTokenAndTheFullName(t *testing.T) {
	srv, calls, _ := server(t, 200, "{}")
	p := provider(t, srv.URL)

	done, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge.app", "abc_DEF-123")})
	if err != nil || len(done) != 1 {
		t.Fatalf("AppendRecords() = %v, %v", done, err)
	}
	got := (*calls)[0]
	if got.Method != http.MethodPost || got.Auth != "Bearer "+madeUpToken || got.Type != "application/json" {
		t.Fatalf("request = %+v", got)
	}
	if got.Body != (body{Name: "_acme-challenge.app.example.com", Type: "TXT", Value: "abc_DEF-123"}) {
		t.Fatalf("body = %+v", got.Body)
	}
}

func TestDeleteSendsDeleteWithTheSameShape(t *testing.T) {
	srv, calls, _ := server(t, 200, "{}")
	p := provider(t, srv.URL)

	done, err := p.DeleteRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "abc")})
	if err != nil || len(done) != 1 {
		t.Fatalf("DeleteRecords() = %v, %v", done, err)
	}
	got := (*calls)[0]
	if got.Method != http.MethodDelete || got.Auth != "Bearer "+madeUpToken || got.Body.Name != "_acme-challenge.example.com" {
		t.Fatalf("request = %+v", got)
	}
}

func TestApexRecordAtTheZone(t *testing.T) {
	srv, calls, _ := server(t, 200, "{}")
	p := provider(t, srv.URL)
	if _, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("@", "v")}); err != nil {
		t.Fatal(err)
	}
	if got := (*calls)[0].Body.Name; got != "example.com" {
		t.Fatalf("name = %q", got)
	}
}

func TestNonTXTIsRefusedBeforeAnyCall(t *testing.T) {
	srv, calls, _ := server(t, 200, "{}")
	p := provider(t, srv.URL)
	_, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{libdns.Address{Name: "www"}})
	if err == nil || !strings.Contains(err.Error(), "only supports TXT") {
		t.Fatalf("err = %v", err)
	}
	if len(*calls) != 0 {
		t.Fatalf("the app was called %d times", len(*calls))
	}
}

func TestAnErrorAnswerIsAnErrorAndStopsTheList(t *testing.T) {
	srv, calls, _ := server(t, 403, `{"error":"acme.not_managed"}`)
	p := provider(t, srv.URL)
	done, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "a"), txt("_acme-challenge", "b")})
	if err == nil || !strings.Contains(err.Error(), "HTTP 403") || !strings.Contains(err.Error(), "acme.not_managed") {
		t.Fatalf("err = %v", err)
	}
	if len(done) != 0 || len(*calls) != 1 {
		t.Fatalf("done = %d, calls = %d", len(done), len(*calls))
	}
	if strings.Contains(err.Error(), madeUpToken) {
		t.Fatal("the error carries the token")
	}
}

func TestARedirectIsNeverFollowed(t *testing.T) {
	var followed bool
	target := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { followed = true }))
	defer target.Close()
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		http.Redirect(w, r, target.URL, http.StatusTemporaryRedirect)
	}))
	defer srv.Close()
	p := provider(t, srv.URL)
	if _, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "a")}); err == nil {
		t.Fatal("a redirect was taken as success")
	}
	if followed {
		t.Fatal("the redirect was followed with the token")
	}
}

func TestTheTokenIsReadAtEveryCall(t *testing.T) {
	srv, calls, _ := server(t, 200, "{}")
	p := provider(t, srv.URL)
	if _, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "a")}); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(p.SecretDirectory, p.TokenFile), []byte("another-made-up-token"), 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := p.DeleteRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "a")}); err != nil {
		t.Fatal(err)
	}
	if (*calls)[1].Auth != "Bearer another-made-up-token" {
		t.Fatalf("the second call sent %q", (*calls)[1].Auth)
	}
}

func TestAMissingOrEmptyTokenFileFailsWithoutACall(t *testing.T) {
	srv, calls, _ := server(t, 200, "{}")
	p := provider(t, srv.URL)
	path := filepath.Join(p.SecretDirectory, p.TokenFile)

	if err := os.WriteFile(path, []byte(" \n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "a")}); err == nil {
		t.Fatal("an empty token file was accepted")
	}
	if err := os.Remove(path); err != nil {
		t.Fatal(err)
	}
	if _, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "a")}); err == nil {
		t.Fatal("a missing token file was accepted")
	}
	if len(*calls) != 0 {
		t.Fatalf("the app was called %d times", len(*calls))
	}
}

func TestAnUnreachableAppIsAnError(t *testing.T) {
	srv := httptest.NewServer(http.NotFoundHandler())
	endpoint := srv.URL
	srv.Close()
	p := provider(t, endpoint)
	_, err := p.AppendRecords(context.Background(), "example.com.", []libdns.Record{txt("_acme-challenge", "a")})
	if err == nil || strings.Contains(err.Error(), madeUpToken) {
		t.Fatalf("err = %v", err)
	}
}

func TestProvisionFillsTheDefaultsAndValidateRefusesBadOnes(t *testing.T) {
	p := &Provider{}
	if err := p.Provision(caddy.Context{}); err != nil {
		t.Fatal(err)
	}
	if p.Endpoint != defaultEndpoint || p.SecretDirectory != defaultSecretDirectory || p.TokenFile != defaultTokenFile {
		t.Fatalf("defaults = %+v", p)
	}
	for _, bad := range []Provider{
		{Endpoint: "ftp://caddy-app/x", SecretDirectory: "/run/caddy/secrets", TokenFile: "T"},
		{Endpoint: "http://user:pw@caddy-app/x", SecretDirectory: "/run/caddy/secrets", TokenFile: "T"},
		{Endpoint: defaultEndpoint, SecretDirectory: "relative", TokenFile: "T"},
		{Endpoint: defaultEndpoint, SecretDirectory: "/run/caddy/secrets", TokenFile: "../T"},
		{Endpoint: defaultEndpoint, SecretDirectory: "/run/caddy/secrets", TokenFile: ".."},
	} {
		if err := bad.Validate(); err == nil {
			t.Fatalf("%+v was accepted", bad)
		}
	}
}

func TestTheModuleIsRegisteredUnderItsName(t *testing.T) {
	if id := (Provider{}).CaddyModule().ID; id != "dns.providers.caddyapp" {
		t.Fatalf("id = %q", id)
	}
}
