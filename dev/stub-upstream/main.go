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
		fmt.Fprintf(w, "stub host=%s path=%s\n", r.Host, r.URL.Path)
	})
	log.Fatal(http.ListenAndServe(":9000", nil))
}
