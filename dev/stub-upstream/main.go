// Development only: answers with the host name it was asked for and the path, behind every upstream name the tests use.
package main

import (
	"crypto/sha1"
	"encoding/base64"
	"fmt"
	"log"
	"net/http"
	"time"
)

func main() {
	http.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/health" {
			fmt.Fprint(w, "ok")
			return
		}
		if r.URL.Path == "/ticks" {
			ticks(w, r)
			return
		}
		// the headers the gate cares about are shown, so a test can see what reaches an upstream
		fmt.Fprintf(w, "stub host=%s path=%s\nremote-user=%q gate-secret=%q cookie=%q\n", r.Host, r.URL.Path, r.Header.Get("Remote-User"), r.Header.Get("X-Gate-Secret"), r.Header.Get("Cookie"))
	})
	log.Fatal(http.ListenAndServe(":9000", nil))
}

// ticks: a long-lived upgraded connection (like a WebSocket) that writes one line per second for up to ten minutes,
// so a test can see whether an open stream through the proxy survives an apply (dev/stream-trial.mjs).
func ticks(w http.ResponseWriter, r *http.Request) {
	if r.Header.Get("Upgrade") == "" {
		http.Error(w, "upgrade required", http.StatusUpgradeRequired)
		return
	}
	hj, ok := w.(http.Hijacker)
	if !ok {
		http.Error(w, "no hijack", http.StatusInternalServerError)
		return
	}
	conn, rw, err := hj.Hijack()
	if err != nil {
		return
	}
	defer conn.Close()
	sum := sha1.Sum([]byte(r.Header.Get("Sec-WebSocket-Key") + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
	fmt.Fprintf(rw, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: %s\r\n\r\n", base64.StdEncoding.EncodeToString(sum[:]))
	rw.Flush()
	for i := 1; i <= 600; i++ {
		if _, err := fmt.Fprintf(rw, "tick %d\n", i); err != nil {
			return
		}
		if rw.Flush() != nil {
			return
		}
		time.Sleep(time.Second)
	}
}
