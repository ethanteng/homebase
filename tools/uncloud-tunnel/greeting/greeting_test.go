package greeting

import (
	"bytes"
	"crypto/ed25519"
	"io"
	"net/netip"
	"testing"
)

const home = "home.tail9f3a.ts.net"

func said(t *testing.T, key ed25519.PrivateKey, to string) []byte {
	t.Helper()
	var heard bytes.Buffer
	if err := Write(&heard, key, Greeting{Home: to, Name: "cloud.example.com", Visitor: netip.MustParseAddr("203.0.113.5")}); err != nil {
		t.Fatal(err)
	}
	return heard.Bytes()
}

func TestAGreetingArrivesWholeAndLeavesTheRest(t *testing.T) {
	public, key, _ := ed25519.GenerateKey(nil)
	heard := bytes.NewReader(append(said(t, key, home), "the visitor's own"...))
	g, err := Read(heard, []ed25519.PublicKey{public}, home)
	if err != nil || g.Name != "cloud.example.com" || g.Visitor.String() != "203.0.113.5" {
		t.Fatalf("heard %+v, %v", g, err)
	}
	if rest, _ := io.ReadAll(heard); string(rest) != "the visitor's own" {
		t.Fatalf("left %q", rest)
	}
}

func TestOnlyTheRelaysGreetingToThisHomeIsBelieved(t *testing.T) {
	public, key, _ := ed25519.GenerateKey(nil)
	_, somebody, _ := ed25519.GenerateKey(nil)
	changed := said(t, key, home)
	changed[20] ^= 1
	for what, heard := range map[string][]byte{
		"somebody else's":     said(t, somebody, home),
		"one to another home": said(t, key, "theirs.tail1234.ts.net"),
		"one changed":         changed,
		"one cut short":       said(t, key, home)[:40],
		"a browser's hello":   {0x16, 0x03, 0x01, 0x02, 0x00, 0x01},
		"nothing":             {},
	} {
		if _, err := Read(bytes.NewReader(heard), []ed25519.PublicKey{public}, home); err == nil {
			t.Errorf("believed %s", what)
		}
	}
}

func TestANewKeyCanBeTrustedBesideTheOld(t *testing.T) {
	before, _, _ := ed25519.GenerateKey(nil)
	after, key, _ := ed25519.GenerateKey(nil)
	if _, err := Read(bytes.NewReader(said(t, key, home)), []ed25519.PublicKey{before, after}, home); err != nil {
		t.Fatal(err)
	}
}
