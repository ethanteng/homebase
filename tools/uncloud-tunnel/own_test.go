package main

import (
	"bufio"
	"context"
	"crypto/ecdsa"
	"crypto/ed25519"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"errors"
	"fmt"
	"io"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"net/url"
	"os"
	"regexp"
	"strings"
	"sync"
	"testing"
	"time"

	"golang.org/x/net/dns/dnsmessage"

	"uncloud.life/uncloud-tunnel/greeting"
	"uncloud.life/uncloud-tunnel/record"
	"uncloud.life/uncloud-tunnel/relay"
)

const (
	ownHome  = "home.tail9f3a.ts.net"
	ownName  = "cloud.example.com"
	ownValue = "home.tail9f3a.go.uncloud.life"
)

// authority vouches for whoever it's asked to, as Let's Encrypt and Tailscale do for real.
type authority struct {
	t     *testing.T
	cert  *x509.Certificate
	key   *ecdsa.PrivateKey
	roots *x509.CertPool
}

func newAuthority(t *testing.T) *authority {
	t.Helper()
	key, _ := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	made := &x509.Certificate{SerialNumber: big.NewInt(1), NotAfter: time.Now().Add(time.Hour), IsCA: true, BasicConstraintsValid: true}
	der, err := x509.CreateCertificate(rand.Reader, made, made, key.Public(), key)
	if err != nil {
		t.Fatal(err)
	}
	cert, _ := x509.ParseCertificate(der)
	roots := x509.NewCertPool()
	roots.AddCert(cert)
	return &authority{t, cert, key, roots}
}

func (a *authority) config(name string) *tls.Config {
	key, _ := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	der, err := x509.CreateCertificate(rand.Reader, &x509.Certificate{
		SerialNumber: big.NewInt(time.Now().UnixNano()), DNSNames: []string{name}, NotAfter: time.Now().Add(time.Hour),
	}, a.cert, key.Public(), a.key)
	if err != nil {
		a.t.Fatal(err)
	}
	return &tls.Config{Certificates: []tls.Certificate{{Certificate: [][]byte{der}, PrivateKey: key}}, NextProtos: []string{"h2", "http/1.1"}}
}

// issued is a certificate that can be refused.
type issued struct {
	config *tls.Config
	refuse func() error
}

func (i issued) TLSConfig() *tls.Config { return i.config.Clone() }
func (i issued) GetCertificate(*tls.ClientHelloInfo) (*tls.Certificate, error) {
	return &i.config.Certificates[0], i.refuse()
}

// world is a home, the relay, and the DNS between them, all on this computer.
type world struct {
	t     *testing.T
	trust *authority
	own   *ownAddress
	heard chan asked
	said  chan string
	relay string // where the relay is
	way   string // the home's way in, which is open to anybody

	mu     sync.Mutex
	value  string
	lookup error
	refuse error
	outage error
}

func (w *world) set(change func()) {
	w.mu.Lock()
	change()
	w.mu.Unlock()
	w.heard <- asked{again: true}
}

func (w *world) record() (string, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	return w.value, w.lookup
}

func newWorld(t *testing.T) *world {
	t.Helper()
	w := &world{t: t, trust: newAuthority(t), heard: make(chan asked), said: make(chan string, 20), lookup: record.ErrMissing}
	public, key, _ := ed25519.GenerateKey(nil)

	uncloud := httptest.NewServer(http.HandlerFunc(func(rw http.ResponseWriter, r *http.Request) {
		if r.Header.Get("Upgrade") == "echo" {
			conn, both, _ := rw.(http.Hijacker).Hijack()
			defer conn.Close()
			fmt.Fprint(both, "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: echo\r\n\r\n")
			both.Flush()
			line, _ := both.ReadString('\n')
			both.WriteString("you said " + line)
			both.Flush()
			return
		}
		if r.URL.Path == "/let-go" {
			// As Uncloud does: the tunnel is told before whoever asked is.
			w.heard <- asked{}
			time.Sleep(300 * time.Millisecond)
		}
		body, _ := io.ReadAll(r.Body)
		fmt.Fprintf(rw, "%s|%s|%s|%d", r.Host, r.Header.Get("X-Forwarded-Proto"), r.Header.Get("X-Forwarded-For"), len(body))
	}))
	t.Cleanup(uncloud.Close)
	origin, _ := url.Parse(uncloud.URL)

	way, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	w.way = way.Addr().String()
	way.Close()

	// Its records, on a name server of their own.
	dns := w.nameServer()
	passing := &relay.Relay{
		Zone: relayZone, Key: key, Roots: w.trust.roots,
		Find: record.Finder{Servers: func(context.Context, string) ([]string, error) { return []string{dns}, nil }},
		Dial: func(ctx context.Context, home string) (net.Conn, error) {
			if home != ownHome {
				return nil, errors.New("nobody there")
			}
			return (&net.Dialer{}).DialContext(ctx, "tcp", w.way)
		},
	}
	visitors, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { visitors.Close() })
	w.relay = visitors.Addr().String()
	go passing.Serve(visitors)

	ctx, stop := context.WithCancel(context.Background())
	soon := 20 * time.Millisecond
	w.own = &ownAddress{
		home: ownHome, zone: relayZone, origin: origin, keys: []ed25519.PublicKey{public},
		wait: waits{missing: time.Hour, on: time.Hour, again: soon, refused: []time.Duration{soon}, finish: 5 * time.Second},
		say:  func(state, name string) { w.said <- state + " " + name },
		find: func(context.Context, string) (string, error) { return w.record() },
		listen: func() (net.Listener, error) {
			inner, err := net.Listen("tcp", w.way)
			if err != nil {
				return nil, err
			}
			return tls.NewListener(inner, w.trust.config(ownHome)), nil
		},
		issuer: func(name string) issuer {
			return issued{w.trust.config(name), func() error { w.mu.Lock(); defer w.mu.Unlock(); return w.refuse }}
		},
		round: func(ctx context.Context, name string, leaf []byte) error {
			w.mu.Lock()
			err := w.outage
			w.mu.Unlock()
			if err != nil {
				return err
			}
			return roundTrip(w.relay, w.trust.roots)(ctx, name, leaf)
		},
	}
	done := make(chan struct{})
	go func() { defer close(done); w.own.run(ctx, w.heard) }()
	t.Cleanup(func() { stop(); <-done })
	return w
}

// nameServer says what record does.
func (w *world) nameServer() string {
	conn, err := net.ListenPacket("udp", "127.0.0.1:0")
	if err != nil {
		w.t.Fatal(err)
	}
	w.t.Cleanup(func() { conn.Close() })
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
			value, err := w.record()
			if name := said.Questions[0].Name; err == nil && name.String() == ownName+"." {
				said.Answers = []dnsmessage.Resource{{
					Header: dnsmessage.ResourceHeader{Name: name, Class: dnsmessage.ClassINET},
					Body:   &dnsmessage.CNAMEResource{CNAME: dnsmessage.MustNewName(value + ".")},
				}}
			} else {
				said.RCode = dnsmessage.RCodeNameError
			}
			packed, _ := said.Pack()
			conn.WriteTo(packed, from)
		}
	}()
	return conn.LocalAddr().String()
}

func (w *world) expect(states ...string) {
	w.t.Helper()
	for _, want := range states {
		select {
		case got := <-w.said:
			if got != want+" "+ownName {
				w.t.Fatalf("said %q, want %q", got, want)
			}
		case <-time.After(20 * time.Second):
			w.t.Fatalf("never said %q", want)
		}
	}
}

func (w *world) browser() *http.Client {
	return &http.Client{Timeout: 10 * time.Second, Transport: &http.Transport{
		ForceAttemptHTTP2: true, TLSClientConfig: &tls.Config{RootCAs: w.trust.roots},
		DialContext: func(ctx context.Context, _, _ string) (net.Conn, error) {
			return (&net.Dialer{}).DialContext(ctx, "tcp", w.relay)
		},
	}}
}

func (w *world) on() {
	w.t.Helper()
	w.heard <- asked{name: ownName}
	w.expect(ownMissing)
	w.set(func() { w.value, w.lookup = ownValue, nil })
	w.expect(ownStarting, ownOn)
}

func TestAnAddressOfTheirOwnOpensTheirUncloud(t *testing.T) {
	w := newWorld(t)
	w.on()
	big := strings.Repeat("x", 3<<20)
	answer, err := w.browser().Post("https://"+ownName+"/files", "text/plain", strings.NewReader(big))
	if err != nil {
		t.Fatal(err)
	}
	defer answer.Body.Close()
	said, _ := io.ReadAll(answer.Body)
	if want := fmt.Sprintf("%s|https|127.0.0.1|%d", ownName, len(big)); string(said) != want || answer.ProtoMajor != 2 {
		t.Fatalf("%s said %q, want %q", answer.Proto, said, want)
	}
}

func TestLiveConnectionsStayOpenThroughTheRelay(t *testing.T) {
	w := newWorld(t)
	w.on()
	conn, err := tls.Dial("tcp", w.relay, &tls.Config{ServerName: ownName, RootCAs: w.trust.roots, NextProtos: []string{"http/1.1"}})
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	conn.SetDeadline(time.Now().Add(10 * time.Second))
	fmt.Fprintf(conn, "GET / HTTP/1.1\r\nHost: %s\r\nConnection: Upgrade\r\nUpgrade: echo\r\n\r\n", ownName)
	both := bufio.NewReader(conn)
	answer, err := http.ReadResponse(both, nil)
	if err != nil || answer.StatusCode != http.StatusSwitchingProtocols {
		t.Fatalf("%v, %v", answer, err)
	}
	fmt.Fprint(conn, "hello\n")
	if line, err := both.ReadString('\n'); line != "you said hello\n" {
		t.Fatalf("%q, %v", line, err)
	}
}

func TestNobodyButTheRelayIsLetInByItsPort(t *testing.T) {
	w := newWorld(t)
	w.on()
	_, theirs, _ := ed25519.GenerateKey(nil)
	for what, first := range map[string]func(io.Writer){
		"a browser":               func(io.Writer) {},
		"somebody with their key": func(to io.Writer) { posing(to, theirs) },
	} {
		outer, err := tls.Dial("tcp", w.way, &tls.Config{ServerName: ownHome, RootCAs: w.trust.roots})
		if err != nil {
			t.Fatal(err)
		}
		outer.SetDeadline(time.Now().Add(5 * time.Second))
		first(outer)
		inner := tls.Client(outer, &tls.Config{ServerName: ownName, RootCAs: w.trust.roots})
		if err := inner.Handshake(); err == nil {
			t.Errorf("%s was let in", what)
		}
		outer.Close()
	}
}

func TestOnlyTheirOwnNameIsAnsweredThere(t *testing.T) {
	w := newWorld(t)
	w.on()
	asking, _ := http.NewRequest("GET", "https://"+ownName+"/api/setup", nil)
	asking.Host = "127.0.0.1"
	answer, err := w.browser().Do(asking)
	if err != nil {
		t.Fatal(err)
	}
	if answer.Body.Close(); answer.StatusCode != http.StatusMisdirectedRequest {
		t.Fatalf("answered %d", answer.StatusCode)
	}
}

func TestItSaysWhatIsInTheWay(t *testing.T) {
	w := newWorld(t)
	w.heard <- asked{name: ownName}
	w.expect(ownMissing)
	w.set(func() { w.value, w.lookup = "theirs.tail1234.go.uncloud.life", nil })
	w.expect(ownDifferent)
	w.set(func() { w.value, w.refuse = ownValue, errors.New("too many") })
	w.expect(ownStarting, ownUnreachable)
	// It's tried again without anybody asking.
	w.mu.Lock()
	w.refuse = nil
	w.mu.Unlock()
	w.expect(ownOn)
	// Its name server not answering says nothing about the record.
	w.set(func() { w.lookup = errors.New("no answer") })
	w.set(func() { w.lookup = nil })
	w.set(func() { w.lookup = record.ErrMissing })
	w.expect(ownMissing)
	w.set(func() { w.lookup = nil })
	w.expect(ownStarting, ownOn)
}

func TestAnAddressLetGoOfStopsOpeningAndCanComeBack(t *testing.T) {
	w := newWorld(t)
	w.on()
	w.heard <- asked{}
	w.heard <- asked{again: true} // Heard only once the last is dealt with.
	if conn, err := net.Dial("tcp", w.way); err == nil {
		conn.Close()
		t.Fatal("its port is still open")
	}
	if answer, err := w.browser().Get("https://" + ownName); err == nil {
		answer.Body.Close()
		t.Fatal("it still opens")
	}
	w.heard <- asked{name: ownName}
	w.expect(ownStarting, ownOn)
}

func TestWhoeverLetsGoOfTheAddressByItIsAnswered(t *testing.T) {
	for _, version := range []string{"h2", "http/1.1"} {
		t.Run(version, func(t *testing.T) {
			w := newWorld(t)
			w.on()
			browser := w.browser()
			browser.Transport.(*http.Transport).ForceAttemptHTTP2 = version == "h2"
			answer, err := browser.Get("https://" + ownName + "/let-go")
			if err != nil {
				t.Fatal(err)
			}
			defer answer.Body.Close()
			if said, err := io.ReadAll(answer.Body); err != nil || !strings.HasPrefix(string(said), ownName) {
				t.Fatalf("said %q, %v", said, err)
			}
			if answer, err := w.browser().Get("https://" + ownName); err == nil {
				answer.Body.Close()
				t.Fatal("it still opens")
			}
		})
	}
}

func TestAnAddressStopsBeingPublishedWhenDNSAndRelayFail(t *testing.T) {
	w := newWorld(t)
	w.on()
	w.set(func() { w.lookup, w.outage = errors.New("DNS timed out"), errors.New("relay unavailable") })
	w.expect(ownUnreachable)
	w.set(func() { w.lookup, w.outage = nil, nil })
	w.expect(ownOn)
}

func TestAnotherValidCertificateDoesNotConfirmThisHome(t *testing.T) {
	trust := newAuthority(t)
	oldHome := trust.config(ownName)
	newHome := trust.config(ownName)
	listener, err := tls.Listen("tcp", "127.0.0.1:0", oldHome)
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	go func() {
		for {
			conn, err := listener.Accept()
			if err != nil {
				return
			}
			conn.(*tls.Conn).Handshake()
			conn.Close()
		}
	}()
	probe := roundTrip(listener.Addr().String(), trust.roots)
	if err := probe(t.Context(), ownName, oldHome.Certificates[0].Certificate[0]); err != nil {
		t.Fatalf("this home's certificate should confirm its route: %v", err)
	}
	if err := probe(t.Context(), ownName, newHome.Certificates[0].Certificate[0]); err == nil {
		t.Fatal("the old home confirmed the new home's route")
	}
}

// quiet opens count connections to the home's way in and says nothing on them.
func (w *world) quiet(count int) []net.Conn {
	w.t.Helper()
	var all []net.Conn
	for range count {
		conn, err := net.Dial("tcp", w.way)
		if err != nil {
			w.t.Fatal(err)
		}
		w.t.Cleanup(func() { conn.Close() })
		all = append(all, conn)
	}
	return all
}

func TestNobodyKeepsTheRelayOutBySayingNothing(t *testing.T) {
	w := newWorld(t)
	w.on()
	all := w.quiet(mostWaiting + 50)
	answer, err := w.browser().Get("https://" + ownName)
	if err != nil {
		t.Fatal(err)
	}
	answer.Body.Close()
	// The oldest gave way, well before the time each has to say who it is.
	all[0].SetReadDeadline(time.Now().Add(5 * time.Second))
	if _, err := all[0].Read(make([]byte, 1)); err == nil || errors.Is(err, os.ErrDeadlineExceeded) {
		t.Fatalf("the oldest is still waiting: %v", err)
	}
	all[len(all)-1].SetReadDeadline(time.Now().Add(100 * time.Millisecond))
	if _, err := all[len(all)-1].Read(make([]byte, 1)); !errors.Is(err, os.ErrDeadlineExceeded) {
		t.Fatalf("the newest was turned away: %v", err)
	}
}

func TestOnlySoManyAreCarriedAtOnce(t *testing.T) {
	public, key, _ := ed25519.GenerateKey(nil)
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	carrying := fromTheRelay(listener, []ed25519.PublicKey{public}, ownHome, ownName, 1, 10)
	defer carrying.Close()
	arrive := func() net.Conn {
		t.Helper()
		conn, err := net.Dial("tcp", listener.Addr().String())
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { conn.Close() })
		posing(conn, key)
		return conn
	}
	arrive()
	first, err := carrying.Accept()
	if err != nil {
		t.Fatal(err)
	}
	refused := arrive()
	refused.SetReadDeadline(time.Now().Add(5 * time.Second))
	if _, err := refused.Read(make([]byte, 1)); err == nil || errors.Is(err, os.ErrDeadlineExceeded) {
		t.Fatalf("one too many was carried: %v", err)
	}
	// Closed twice, as a server may, it makes room for one.
	first.Close()
	first.Close()
	arrive()
	if _, err := carrying.Accept(); err != nil {
		t.Fatal(err)
	}
}

func TestWhatUncloudAsksForIsReadALineAtATime(t *testing.T) {
	heard := make(chan asked, 10)
	listenTo(strings.NewReader("domain Cloud.Example.com\ncheck\nnonsense here\n\ndomain\r\n"), heard)
	close(heard)
	var got []asked
	for one := range heard {
		got = append(got, one)
	}
	if fmt.Sprint(got) != fmt.Sprint([]asked{{name: ownName}, {again: true}, {}}) {
		t.Fatalf("%v", got)
	}
}

// Kept the same as RemoteAccessOptions.BuiltinOwn.
func TestUncloudReadsHowTheAddressIsDoing(t *testing.T) {
	pattern := regexp.MustCompile(`^uncloud-tunnel: domain=(missing|different|starting|on|unreachable) (\S+)$`)
	for _, state := range []string{ownMissing, ownDifferent, ownStarting, ownOn, ownUnreachable} {
		found := pattern.FindStringSubmatch(line("domain=%s %s", state, ownName))
		if found == nil || found[1] != state || found[2] != ownName {
			t.Errorf("%s: read %v", state, found)
		}
	}
}

func TestTheKeysBuiltInAreKeys(t *testing.T) {
	if _, err := keysFrom(relayKeys); err != nil {
		t.Fatal(err)
	}
	if _, err := keysFrom("bm90IGEga2V5"); err == nil {
		t.Fatal("took something that isn't a key")
	}
}

// posing greets a home as the relay would, signed by somebody else.
func posing(to io.Writer, key ed25519.PrivateKey) {
	greeting.Write(to, key, greeting.Greeting{Home: ownHome, Name: ownName, Visitor: netip.MustParseAddr("198.51.100.7")})
}
