// The proxy: Caddy with the standard modules plus the three modules of this project.
package main

import (
	caddycmd "github.com/caddyserver/caddy/v2/cmd"

	_ "github.com/caddyserver/caddy/v2/modules/standard"

	_ "caddyproxy/appdns"
	_ "caddyproxy/guard"
	_ "caddyproxy/netcp"
)

func main() {
	caddycmd.Main()
}
