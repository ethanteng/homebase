// Command uncloud-relay runs Uncloud's relay (package relay, docs/own-address.md).
//
//	uncloud-relay -zone go.uncloud.life -key /var/lib/uncloud-relay/key
//	uncloud-relay -key /var/lib/uncloud-relay/key -public     says the half homes have to know, making the key if there's none
package main

import (
	"crypto/ed25519"
	"encoding/base64"
	"errors"
	"flag"
	"fmt"
	"io/fs"
	"log"
	"net"
	"net/http"
	"os"
	"strings"
	"time"

	"golang.org/x/net/netutil"

	"uncloud.life/uncloud-tunnel/relay"
)

func main() {
	log.SetFlags(0) // Whatever runs this says when.
	zone := flag.String("zone", "go.uncloud.life", "the name homes' records lead to")
	file := flag.String("key", "", "the file with the key greetings are signed with, made if it isn't there (required)")
	public := flag.Bool("public", false, "say the public half of the key, and nothing more")
	https := flag.String("https", ":443", "where visitors arrive")
	plain := flag.String("http", ":80", "where those without https:// do")
	flag.Parse()

	if *file == "" {
		log.Fatal("uncloud-relay needs -key, a file to keep its key in")
	}
	key, err := keyIn(*file)
	if err != nil {
		log.Fatalf("uncloud-relay couldn't use the key in %s: %v", *file, err)
	}
	if *public {
		fmt.Println(base64.StdEncoding.EncodeToString(key.Public().(ed25519.PublicKey)))
		return
	}

	passing := &relay.Relay{Zone: *zone, Key: key}
	visitors, err := net.Listen("tcp", *https)
	if err != nil {
		log.Fatal(err)
	}
	redirects, err := net.Listen("tcp", *plain)
	if err != nil {
		visitors.Close()
		log.Fatal(err)
	}
	server := &http.Server{
		Handler: passing.OnToHTTPS(), ReadTimeout: 10 * time.Second, WriteTimeout: 30 * time.Second,
		IdleTimeout: 30 * time.Second, MaxHeaderBytes: 16 << 10,
	}
	const maxRedirectConnections = 2000
	go func() { log.Fatal(server.Serve(netutil.LimitListener(redirects, maxRedirectConnections))) }()
	log.Printf("carrying names that lead to %s", *zone)
	log.Fatal(passing.Serve(visitors))
}

// keyIn reads the key kept in file, or makes one and keeps it there. Every home knows the public half, so one that's
// lost can only be replaced by a release of Uncloud: it's never written over.
func keyIn(file string) (ed25519.PrivateKey, error) {
	kept, err := os.ReadFile(file)
	if errors.Is(err, fs.ErrNotExist) {
		_, key, err := ed25519.GenerateKey(nil)
		if err != nil {
			return nil, err
		}
		out, err := os.OpenFile(file, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o600)
		if err != nil {
			return nil, err
		}
		_, err = out.WriteString(base64.StdEncoding.EncodeToString(key.Seed()) + "\n")
		if err = errors.Join(err, out.Sync(), out.Close()); err != nil {
			os.Remove(file)
			return nil, err
		}
		return key, nil
	}
	if err != nil {
		return nil, err
	}
	seed, err := base64.StdEncoding.DecodeString(strings.TrimSpace(string(kept)))
	if err != nil || len(seed) != ed25519.SeedSize {
		return nil, errors.New("that isn't a key")
	}
	return ed25519.NewKeyFromSeed(seed), nil
}
