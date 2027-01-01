package record

import (
	"context"
	"errors"
	"net"
	"strings"
	"testing"

	"golang.org/x/net/dns/dnsmessage"
)

const zone = "go.uncloud.life"

func TestARecordsValueSaysWhoseHomeItIs(t *testing.T) {
	value, ok := For("Uncloud.tail9f3a.ts.net.", zone)
	if !ok || value != "uncloud.tail9f3a.go.uncloud.life" {
		t.Fatalf("For: %q, %v", value, ok)
	}
	if home, ok := Home(strings.ToUpper(value)+".", zone); !ok || home != "uncloud.tail9f3a.ts.net" {
		t.Fatalf("Home: %q, %v", home, ok)
	}
}

func TestNothingElseIsAHome(t *testing.T) {
	for _, value := range []string{
		"", zone, "uncloud.go.uncloud.life", "a.uncloud.tail9f3a.go.uncloud.life", "uncloud.tail9f3a.ts.net",
		"uncloud.tail9f3a.go.uncloud.life.example.com", "un_cloud.tail9f3a.go.uncloud.life", ".tail9f3a.go.uncloud.life",
		"-a.tail9f3a.go.uncloud.life", "uncloud.tail9f3axgo.uncloud.life", "127.0.0.1",
	} {
		if home, ok := Home(value, zone); ok {
			t.Errorf("%q is %q", value, home)
		}
	}
	for _, home := range []string{"", "ts.net", "uncloud.ts.net", "a.b.c.ts.net", "uncloud.example.com"} {
		if value, ok := For(home, zone); ok {
			t.Errorf("%q has %q", home, value)
		}
	}
}

// nameServer answers from records: "CNAME …", "A" for something else, "NS" for a zone others have, and NXDOMAIN for
// what isn't there.
func nameServer(t *testing.T, records map[string]string) string {
	t.Helper()
	conn, err := net.ListenPacket("udp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { conn.Close() })
	go func() {
		heard := make([]byte, 512)
		for {
			n, from, err := conn.ReadFrom(heard)
			if err != nil {
				return
			}
			var said dnsmessage.Message
			if said.Unpack(heard[:n]) != nil {
				continue
			}
			said.Response, said.Authoritative = true, true
			asked := said.Questions[0].Name
			header := dnsmessage.ResourceHeader{Name: asked, Class: dnsmessage.ClassINET}
			switch what, to, _ := strings.Cut(records[strings.ToLower(asked.String())], " "); what {
			case "CNAME":
				said.Answers = []dnsmessage.Resource{{Header: header, Body: &dnsmessage.CNAMEResource{CNAME: dnsmessage.MustNewName(to)}}}
			case "A":
				said.Answers = []dnsmessage.Resource{{Header: header, Body: &dnsmessage.AResource{A: [4]byte{203, 0, 113, 9}}}}
			case "REFUSED":
				said.RCode = dnsmessage.RCodeRefused
			case "TXT": // Something's there, but nothing that says where.
			default:
				said.RCode = dnsmessage.RCodeNameError
			}
			if packed, err := said.Pack(); err == nil {
				conn.WriteTo(packed, from)
			}
		}
	}()
	return conn.LocalAddr().String()
}

func finding(server string, zones ...string) Finder {
	return Finder{Servers: func(_ context.Context, zone string) ([]string, error) {
		for _, one := range zones {
			if one == zone {
				return []string{server}, nil
			}
		}
		return nil, &net.DNSError{Err: "no such host", Name: zone, IsNotFound: true}
	}}
}

func TestTheRecordIsFollowedToItsHome(t *testing.T) {
	const value = "uncloud.tail9f3a.go.uncloud.life"
	find := finding(nameServer(t, map[string]string{
		"cloud.example.com.":      "CNAME Uncloud.tail9f3a.go.uncloud.life.",
		"files.home.example.com.": "CNAME cloud.example.com.",
		"plain.example.com.":      "A",
		"note.example.com.":       "TXT",
		"round.example.com.":      "CNAME round.example.com.",
		"broken.example.com.":     "REFUSED",
	}), "example.com")
	for name, want := range map[string]error{
		"cloud.example.com":      nil,
		"Cloud.Example.com.":     nil,
		"files.home.example.com": nil,
		"plain.example.com":      ErrDifferent,
		"round.example.com":      ErrDifferent,
		"note.example.com":       ErrMissing,
		"gone.example.com":       ErrMissing,
		"cloud.nobodys.com":      ErrMissing,
	} {
		got, err := find.Value(context.Background(), name, zone)
		if !errors.Is(err, want) || (want == nil && got != value) {
			t.Errorf("%s: %q, %v, want %v", name, got, err, want)
		}
	}
	// Not knowing isn't the same as its being gone.
	if _, err := find.Value(context.Background(), "broken.example.com", zone); err == nil || errors.Is(err, ErrMissing) || errors.Is(err, ErrDifferent) {
		t.Errorf("a name server that wouldn't say: %v", err)
	}
}

func TestTheNameItselfIsNeverAskedOfTheNearestResolver(t *testing.T) {
	find := Finder{Servers: func(_ context.Context, zone string) ([]string, error) {
		if zone == "cloud.example.com" {
			t.Error("asked about the name, which a resolver would remember isn't there")
		}
		return nil, &net.DNSError{IsNotFound: true}
	}}
	find.Value(context.Background(), "cloud.example.com", zone)
}
