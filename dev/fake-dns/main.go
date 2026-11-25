// Development only: a small fake of the DNS provider's API (login, logout, infoDnsZone, infoDnsRecords, updateDnsRecords) with an in-memory zone, plus a control
// door (/_ctl/...) for tests and two fake "what is my address" services (/ipa, /ipb). It proves OUR side of the contract, not that the real provider behaves like it
// (docs/ARCHITECTURE.md, sections 8 and 9). Nothing here is real: example names and documentation addresses only.
package main

import (
	"encoding/json"
	"fmt"
	"log"
	"net/http"
	"strconv"
	"strings"
	"sync"
)

type record struct {
	ID          string `json:"id,omitempty"`
	HostName    string `json:"hostname"`
	Type        string `json:"type"`
	Priority    string `json:"priority,omitempty"`
	Destination string `json:"destination"`
	Delete      bool   `json:"deleterecord,omitempty"`
}

var (
	mu       sync.Mutex
	zones    = map[string][]record{}
	nextID   = 100
	sessions = map[string]bool{}
	mode     = "none" // none, expire, partial, ratelimit
	ipA      = "198.51.100.7"
	ipB      = "198.51.100.7"
	calls    = map[string]int{}
)

func seed() {
	zones = map[string][]record{
		"example.com": {
			{ID: "1", HostName: "@", Type: "A", Destination: "192.0.2.10"},
			{ID: "2", HostName: "app", Type: "A", Destination: "192.0.2.20"},
			{ID: "3", HostName: "www", Type: "CNAME", Destination: "example.com."},
			{ID: "4", HostName: "@", Type: "TXT", Destination: "v=spf1 -all"},
			{ID: "5", HostName: "@", Type: "MX", Priority: "10", Destination: "mail.example.com"},
			{ID: "6", HostName: "_acme-challenge", Type: "TXT", Destination: "challenge-token"},
		},
		"example.org": {},
	}
	nextID = 100
	sessions = map[string]bool{}
	mode = "none"
	ipA, ipB = "198.51.100.7", "198.51.100.7"
	calls = map[string]int{}
}

func reply(w http.ResponseWriter, action, status, short string, data any) {
	w.Header().Set("Content-Type", "application/json")
	_ = json.NewEncoder(w).Encode(map[string]any{"action": action, "status": status, "shortmessage": short, "longmessage": short, "responsedata": data})
}

func api(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Action string `json:"action"`
		Param  struct {
			Customer string `json:"customernumber"`
			APIKey   string `json:"apikey"`
			Password string `json:"apipassword"`
			Session  string `json:"apisessionid"`
			Domain   string `json:"domainname"`
			Set      struct {
				Records []record `json:"dnsrecords"`
			} `json:"dnsrecordset"`
		} `json:"param"`
	}
	_ = json.NewDecoder(r.Body).Decode(&req)
	mu.Lock()
	defer mu.Unlock()
	calls[req.Action]++
	if mode == "ratelimit" {
		w.WriteHeader(http.StatusTooManyRequests)
		reply(w, req.Action, "error", "Too many requests", nil)
		return
	}
	if req.Action == "login" {
		if req.Param.APIKey == "" || req.Param.APIKey == "wrong" || req.Param.Password == "" {
			reply(w, "login", "error", "Login failed", nil)
			return
		}
		id := "s" + strconv.Itoa(len(sessions)+1) + "-" + req.Param.Customer
		sessions[id] = true
		reply(w, "login", "success", "Login successful", map[string]string{"apisessionid": id})
		return
	}
	if req.Action == "logout" {
		delete(sessions, req.Param.Session)
		reply(w, "logout", "success", "Logout successful", nil)
		return
	}
	if mode == "expire" || !sessions[req.Param.Session] {
		reply(w, req.Action, "error", "Session expired or invalid", nil)
		return
	}
	d := strings.TrimSuffix(req.Param.Domain, ".")
	zone, ok := zones[d]
	if !ok {
		reply(w, req.Action, "error", "Domain not found in this account", nil)
		return
	}
	switch req.Action {
	case "infoDnsZone":
		reply(w, req.Action, "success", "Zone found", map[string]any{"name": d, "ttl": "3600", "serial": "2026112501", "refresh": "28800", "retry": "7200", "expire": "1209600", "dnssecstatus": false})
	case "infoDnsRecords":
		reply(w, req.Action, "success", "Records found", map[string]any{"dnsrecords": zone})
	case "updateDnsRecords":
		applied := 0
		for _, rec := range req.Param.Set.Records {
			if mode == "partial" && applied == 1 {
				zones[d] = zone
				reply(w, req.Action, "error", "Update failed after the first record", nil)
				return
			}
			switch {
			case rec.Delete:
				for i := range zone {
					if zone[i].ID == rec.ID {
						zone = append(zone[:i], zone[i+1:]...)
						break
					}
				}
			case rec.ID != "":
				for i := range zone {
					if zone[i].ID == rec.ID {
						rec.Delete = false
						zone[i] = rec
					}
				}
			default:
				nextID++
				rec.ID = strconv.Itoa(nextID)
				zone = append(zone, rec)
			}
			applied++
		}
		zones[d] = zone
		reply(w, req.Action, "success", "Records updated", map[string]any{"dnsrecords": zone})
	default:
		reply(w, req.Action, "error", "Unknown action", nil)
	}
}

func ctl(w http.ResponseWriter, r *http.Request) {
	mu.Lock()
	defer mu.Unlock()
	path := strings.TrimPrefix(r.URL.Path, "/_ctl/")
	switch {
	case path == "reset":
		seed()
	case path == "mode":
		var b struct {
			Mode string `json:"mode"`
		}
		_ = json.NewDecoder(r.Body).Decode(&b)
		mode = b.Mode
	case path == "ip":
		var b struct{ A, B string }
		_ = json.NewDecoder(r.Body).Decode(&b)
		ipA, ipB = b.A, b.B
	case path == "stats":
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(calls)
		return
	case strings.HasPrefix(path, "zone/"):
		d := strings.TrimPrefix(path, "zone/")
		if r.Method != http.MethodGet {
			var recs []record
			_ = json.NewDecoder(r.Body).Decode(&recs)
			for i := range recs {
				if recs[i].ID == "" {
					nextID++
					recs[i].ID = strconv.Itoa(nextID)
				}
			}
			zones[d] = recs
		}
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(zones[d])
		return
	}
	fmt.Fprint(w, "ok")
}

func main() {
	seed()
	http.HandleFunc("/", api)
	http.HandleFunc("/_ctl/", ctl)
	// two fake services that say which address the caller has (the answers are set through /_ctl/ip; "garbage" and "slow" are for tests)
	http.HandleFunc("/ipa", func(w http.ResponseWriter, _ *http.Request) { mu.Lock(); v := ipA; mu.Unlock(); fmt.Fprint(w, v+"\n") })
	http.HandleFunc("/ipb", func(w http.ResponseWriter, _ *http.Request) { mu.Lock(); v := ipB; mu.Unlock(); fmt.Fprint(w, v+"\n") })
	log.Fatal(http.ListenAndServe(":8053", nil))
}
