// Development only: answers the login and logout calls of the DNS provider's API (and an empty record list),
// so "test connection" and the module's provisioning can be tried without a real account (ARCHITECTURE.md, section 8).
package main

import (
	"encoding/json"
	"log"
	"net/http"
)

func main() {
	http.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		var req struct {
			Action string `json:"action"`
			Param  struct {
				APIKey string `json:"apikey"`
			} `json:"param"`
		}
		_ = json.NewDecoder(r.Body).Decode(&req)
		w.Header().Set("Content-Type", "application/json")
		if req.Action == "login" && req.Param.APIKey == "" {
			_ = json.NewEncoder(w).Encode(map[string]any{"action": "login", "status": "error", "shortmessage": "Login failed", "longmessage": "Invalid credentials"})
			return
		}
		data := map[string]any{}
		switch req.Action {
		case "login":
			data["apisessionid"] = "fake-session"
		case "infoDnsRecords":
			data["dnsrecords"] = []any{}
		}
		_ = json.NewEncoder(w).Encode(map[string]any{"action": req.Action, "status": "success", "responsedata": data})
	})
	log.Fatal(http.ListenAndServe(":8053", nil))
}
