// Development only: answers with the host name it was asked for and the path, behind every upstream name the tests use.
package main

import (
	"fmt"
	"log"
	"net/http"
)

func main() {
	http.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path == "/health" {
			fmt.Fprint(w, "ok")
			return
		}
		// the headers the gate cares about are shown, so a test can see what reaches an upstream
		fmt.Fprintf(w, "stub host=%s path=%s\nremote-user=%q gate-secret=%q cookie=%q\n", r.Host, r.URL.Path, r.Header.Get("Remote-User"), r.Header.Get("X-Gate-Secret"), r.Header.Get("Cookie"))
	})
	log.Fatal(http.ListenAndServe(":9000", nil))
}
