// The proxy: Caddy with its standard modules, but for one, plus the three modules of this project.
package main

import (
	caddycmd "github.com/caddyserver/caddy/v2/cmd"

	// the list of github.com/caddyserver/caddy/v2/modules/standard (v2.11.9) without caddypki/acmeserver: this proxy is no certificate authority for others, the app never
	// writes an "acme_server" handler, and what is not built in needs no care. Compare the list when Caddy is raised.
	_ "github.com/caddyserver/caddy/v2/caddyconfig/caddyfile"
	_ "github.com/caddyserver/caddy/v2/modules/caddyevents"
	_ "github.com/caddyserver/caddy/v2/modules/caddyevents/eventsconfig"
	_ "github.com/caddyserver/caddy/v2/modules/caddyfs"
	_ "github.com/caddyserver/caddy/v2/modules/caddyhttp/standard"
	_ "github.com/caddyserver/caddy/v2/modules/caddypki"
	_ "github.com/caddyserver/caddy/v2/modules/caddytls"
	_ "github.com/caddyserver/caddy/v2/modules/caddytls/distributedstek"
	_ "github.com/caddyserver/caddy/v2/modules/caddytls/standardstek"
	_ "github.com/caddyserver/caddy/v2/modules/filestorage"
	_ "github.com/caddyserver/caddy/v2/modules/logging"
	_ "github.com/caddyserver/caddy/v2/modules/metrics"

	_ "caddyproxy/appdns"
	_ "caddyproxy/guard"
	_ "caddyproxy/netcp"
)

func main() {
	caddycmd.Main()
}
