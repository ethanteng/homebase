package main

import (
	"bufio"
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"net/url"
	"regexp"
	"strings"
	"testing"
	"time"

	"tailscale.com/ipn"
	"tailscale.com/ipn/ipnstate"
)

// The patterns from src/Homebase.Server/RemoteAccess.cs, copied verbatim. Uncloud reads this
// program's output with them, and the two halves are written in different languages by people
// who cannot see each other — so the contract is held here rather than assumed.
var (
	uncloudReadsAddress = regexp.MustCompile(`^uncloud-tunnel: url=https://([^\s/]+)/?$`)
	uncloudReadsSignIn  = regexp.MustCompile(`^uncloud-tunnel: signin=(\S+)$`)
	uncloudReadsAllow   = regexp.MustCompile(`^uncloud-tunnel: allow=(\S+)$`)
	uncloudReadsTrouble = regexp.MustCompile(`^uncloud-tunnel: trouble=(.+)$`)
	uncloudReadsExpiry  = regexp.MustCompile(`^uncloud-tunnel: expires=(never|\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z)$`)
	uncloudReadsVault   = regexp.MustCompile(`^uncloud-tunnel: vault=(https://[^\s/]+)/?$`)
)

func TestUncloudReadsTheAddressAsABareName(t *testing.T) {
	// Uncloud compares what it reads here against the Host header a browser sends, which
	// carries no scheme. Announcing one would refuse every request through the tunnel.
	found := uncloudReadsAddress.FindStringSubmatch(line("url=https://%s", "home.tail9f3a.ts.net"))
	if found == nil {
		t.Fatalf("Uncloud cannot read %q", line("url=https://%s", "home.tail9f3a.ts.net"))
	}
	if found[1] != "home.tail9f3a.ts.net" {
		t.Fatalf("Uncloud would answer to %q, which is not a name any browser asks for", found[1])
	}
}

func TestUncloudReadsTheSignInAsAWholeLink(t *testing.T) {
	// This one is put in front of a person to follow, so it keeps its scheme.
	const link = "https://login.tailscale.com/a/10692893011e9b"
	found := uncloudReadsSignIn.FindStringSubmatch(line("signin=%s", link))
	if found == nil || found[1] != link {
		t.Fatalf("Uncloud cannot read the sign-in out of %q", line("signin=%s", link))
	}
}

func TestUncloudReadsTheFunnelLinkAsAWholeLink(t *testing.T) {
	// The second yes, and a different one: this one is about the tailnet rather than this host,
	// so Uncloud has to be able to tell the two apart and say which is being waited on.
	const link = "https://login.tailscale.com/f/funnel?node=nodekey%3Aabc123"
	found := uncloudReadsAllow.FindStringSubmatch(line("allow=%s", link))
	if found == nil || found[1] != link {
		t.Fatalf("Uncloud cannot read the funnel link out of %q", line("allow=%s", link))
	}
	if uncloudReadsSignIn.MatchString(line("allow=%s", link)) {
		t.Fatal("Uncloud would take the funnel link for a sign-in and ask the wrong thing of somebody")
	}
}

func TestFailSaysWhyInOneLineUncloudCanRead(t *testing.T) {
	// fail's own wording wraps over several lines, and the panel reads one. Whatever is left
	// after flattening is the only account the person who can fix this ever sees.
	const message = "uncloud-tunnel brought home.tail9f3a.ts.net onto the tailnet\nbut couldn't " +
		"open it to the internet: Funnel not available; HTTPS must be enabled."
	said := line("trouble=%s", strings.Join(strings.Fields(message), " "))
	found := uncloudReadsTrouble.FindStringSubmatch(said)
	if found == nil {
		t.Fatalf("Uncloud cannot read the trouble out of %q", said)
	}
	if strings.ContainsAny(found[1], "\r\n") {
		t.Fatalf("the trouble arrives in pieces: %q", found[1])
	}
	if !strings.Contains(found[1], "HTTPS must be enabled") {
		t.Fatalf("the part that says what to do went missing: %q", found[1])
	}
}

func TestUncloudReadsWhenTheHostHasToBeApprovedAgain(t *testing.T) {
	// A tailnet's own time zone, and a fraction of a second, are both things Uncloud wouldn't read.
	at := time.Date(2027, 3, 21, 1, 2, 3, 456, time.FixedZone("", -7*60*60))
	for want, expiry := range map[string]*time.Time{"2027-03-21T08:02:03Z": &at, "never": nil} {
		report := line("expires=%s", approvedUntil(&ipnstate.PeerStatus{InNetworkMap: true, KeyExpiry: expiry}))
		found := uncloudReadsExpiry.FindStringSubmatch(report)
		if found == nil || found[1] != want {
			t.Errorf("Uncloud reads %q out of %q, not %q", found, report, want)
		}
	}
	if got := approvedUntil(&ipnstate.PeerStatus{InNetworkMap: true, KeyExpiry: &time.Time{}}); got != "never" {
		t.Errorf("a key that doesn't expire was said to at %s", got)
	}
	for _, self := range []*ipnstate.PeerStatus{nil, {HostName: "uncloud"}} {
		if got := approvedUntil(self); got != "" {
			t.Errorf("without a network map, key expiry was reported as %q", got)
		}
	}
	for _, message := range []string{"url=https://home.tail9f3a.ts.net", "expires=unknown", "expires="} {
		if uncloudReadsExpiry.MatchString(line("%s", message)) {
			t.Errorf("%q was read as a key expiry report", message)
		}
	}
}

func TestAHostTailscaleSignedOutIsNoticed(t *testing.T) {
	// reads answers with each state in turn, and ends the wait once they've all been read.
	reads := func(states ...string) bool {
		ctx, stop := context.WithCancel(context.Background())
		defer stop()
		next := 0
		return signedOut(ctx, time.Millisecond, func(context.Context) (string, error) {
			if next == len(states) {
				stop()
				return "Running", nil
			}
			next++
			if states[next-1] == "" {
				return "", errors.New("no answer")
			}
			return states[next-1], nil
		})
	}
	if !reads("Running", "NeedsLogin", "NeedsLogin") {
		t.Error("an expired key went unnoticed, so Uncloud would call a dead address on")
	}
	if !reads("NeedsLogin", "", "NeedsLogin") {
		t.Error("a status that couldn't be read hid an expired key")
	}
	for _, states := range [][]string{
		{"Running", "Running"},
		{"NeedsLogin", "Running", "NeedsLogin", "Running"},
		{"Starting", "Starting", "Stopped", "NoState"},
		{"", "", ""},
	} {
		if reads(states...) {
			t.Errorf("%q took the tunnel down", states)
		}
	}
}

func TestASlowStatusReadDoesNotStopCheckingForSignOut(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), time.Second)
	defer cancel()
	reads := 0
	found := signedOut(ctx, time.Millisecond, func(read context.Context) (string, error) {
		reads++
		if reads == 1 {
			<-read.Done()
			return "", read.Err()
		}
		return ipn.NeedsLogin.String(), nil
	})
	if !found || reads != 3 {
		t.Fatalf("sign-out after a timed-out read: found = %t, reads = %d", found, reads)
	}
}

// announced is the name the tunnel's tests say it announced in url=.
const announced = "home.tail9f3a.ts.net"

func TestOnlyTheAnnouncedNameIsCarried(t *testing.T) {
	// Uncloud takes a request that doesn't ask for the tunnel's name, over loopback, for somebody
	// at the computer: allowed to make the first account, and charged to their throttle. Through
	// the tunnel, nobody may ask for any other name.
	reached := make(chan string, 16)
	origin := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		reached <- r.Host
	}))
	defer origin.Close()
	target, _ := url.Parse(origin.URL)
	front := httptest.NewServer(carrier(target, announced))
	defer front.Close()

	ask := func(host string) int {
		request, _ := http.NewRequest(http.MethodPost, front.URL+"/api/setup", nil)
		request.Host = host
		response, err := http.DefaultClient.Do(request)
		if err != nil {
			t.Fatal(err)
		}
		response.Body.Close()
		return response.StatusCode
	}
	for _, host := range []string{"127.0.0.1", "127.0.0.1:5210", "localhost", "[::1]", "[::1]:443", "somewhere.else", "home.tail9f3a.ts.net.evil.example"} {
		if status := ask(host); status != http.StatusMisdirectedRequest {
			t.Errorf("a request for %q was answered %d, not refused", host, status)
		}
	}
	select {
	case host := <-reached:
		t.Fatalf("a request for %q reached Uncloud", host)
	default:
	}
	// The name itself, however it's written.
	for _, host := range []string{announced, "HOME.tail9f3a.ts.net", announced + ":443", announced + "."} {
		if status := ask(host); status != http.StatusOK {
			t.Errorf("a request for %q was answered %d", host, status)
		}
		<-reached
	}
}

func TestUncloudHearsWhoAskedAndHowButNotWhatTheyClaim(t *testing.T) {
	type heard struct{ host, proto, forwardedFor, forwardedHost string }
	got := make(chan heard, 1)
	origin := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		got <- heard{r.Host, r.Header.Get("X-Forwarded-Proto"), r.Header.Get("X-Forwarded-For"), r.Header.Get("X-Forwarded-Host")}
	}))
	defer origin.Close()
	target, _ := url.Parse(origin.URL)
	front := httptest.NewServer(carrier(target, announced))
	defer front.Close()

	request, _ := http.NewRequest(http.MethodPost, front.URL+"/api/session", nil)
	request.Host = announced
	request.Header.Set("X-Forwarded-For", "203.0.113.9")
	request.Header.Set("X-Forwarded-Host", "somewhere.else")
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		t.Fatal(err)
	}
	response.Body.Close()

	h := <-got
	if h.host != announced {
		t.Errorf("Uncloud heard it was asked for %q", h.host)
	}
	if h.proto != "https" {
		t.Errorf("Uncloud heard the request came over %q, not https", h.proto)
	}
	// Uncloud throttles sign-in guesses by this address. One a client could choose would let it
	// guess forever, or lock somebody else out.
	if h.forwardedFor != "127.0.0.1" {
		t.Errorf("Uncloud heard the client was %q, not where the connection came from", h.forwardedFor)
	}
	if h.forwardedHost != "" {
		t.Errorf("the client's own X-Forwarded-Host reached Uncloud: %q", h.forwardedHost)
	}
}

// funnelled hands out each accepted connection as Funnel does: through a relay whose own address
// is all the connection itself shows, with the client's in Src.
type funnelled struct {
	net.Listener
	src netip.AddrPort
}

func (l funnelled) Accept() (net.Conn, error) {
	c, err := l.Listener.Accept()
	if err != nil {
		return nil, err
	}
	return &ipn.FunnelConn{Conn: c, Src: l.src}, nil
}

func TestEverybodyIsTheirOwnClientNotTheRelays(t *testing.T) {
	// Everybody a Funnel relay carries arrives from its address. Passed on as the client's, one
	// stranger's wrong guesses would use up the sign-in throttle for the whole household.
	got := make(chan string, 1)
	origin := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		got <- r.Header.Get("X-Forwarded-For")
	}))
	defer origin.Close()
	target, _ := url.Parse(origin.URL)

	inner, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	server := serving(carrier(target, announced))
	go server.Serve(funnelled{inner, netip.MustParseAddrPort("198.51.100.7:51234")})
	defer server.Close()

	request, _ := http.NewRequest(http.MethodGet, "http://"+inner.Addr().String()+"/api/session", nil)
	request.Host = announced
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		t.Fatal(err)
	}
	response.Body.Close()
	if client := <-got; client != "198.51.100.7" {
		t.Fatalf("the client was passed on as %q, not 198.51.100.7, where Funnel said it was", client)
	}
}

func TestTheClientIsFoundUnderTheTLS(t *testing.T) {
	// What ListenFunnel hands out: TLS, ended here, over the FunnelConn that knows the client.
	a, b := net.Pipe()
	defer a.Close()
	defer b.Close()
	under := &ipn.FunnelConn{Conn: a, Src: netip.MustParseAddrPort("[2001:db8::7]:443")}
	if client := clientOf(tls.Server(under, &tls.Config{})); client != "2001:db8::7" {
		t.Fatalf("found the client at %q", client)
	}

	// Anything not over Funnel is where its connection says.
	inner, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer inner.Close()
	go func() {
		if c, err := net.Dial("tcp", inner.Addr().String()); err == nil {
			defer c.Close()
			time.Sleep(100 * time.Millisecond)
		}
	}()
	c, err := inner.Accept()
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	if client := clientOf(c); client != "127.0.0.1" {
		t.Fatalf("found a plain connection's client at %q", client)
	}
}

func TestUncloudNeverTakesTheVaultForItsOwnAddress(t *testing.T) {
	// Uncloud answers to whatever url= names. Were the vault's line read as that, Uncloud would
	// answer to name:8443 and refuse its own name on 443: everybody's files, gone from outside.
	said := line("vault=https://%s:%d", announced, vaultPort)
	for kind, pattern := range map[string]*regexp.Regexp{
		"address": uncloudReadsAddress, "sign-in": uncloudReadsSignIn,
		"funnel link": uncloudReadsAllow, "trouble": uncloudReadsTrouble,
	} {
		if pattern.MatchString(said) {
			t.Fatalf("Uncloud would read %q as its %s", said, kind)
		}
	}
}

// behindTheVaultPort starts a stand-in for the vault, and the tunnel's side in front of it.
func behindTheVaultPort(t *testing.T, handler http.HandlerFunc) *httptest.Server {
	t.Helper()
	origin := httptest.NewServer(handler)
	t.Cleanup(origin.Close)
	target, _ := url.Parse(origin.URL)
	front := httptest.NewServer(carrier(target, announced))
	t.Cleanup(front.Close)
	return front
}

func TestTheVaultHearsTheNameAndPortItWasAskedFor(t *testing.T) {
	// Bitwarden's apps ask for name:8443. The port doesn't make it another name, and Vaultwarden
	// builds its links from what arrives, so it arrives whole.
	got := make(chan string, 1)
	front := behindTheVaultPort(t, func(w http.ResponseWriter, r *http.Request) { got <- r.Host })
	request, _ := http.NewRequest(http.MethodPost, front.URL+"/identity/connect/token", nil)
	request.Host = fmt.Sprintf("%s:%d", announced, vaultPort)
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		t.Fatal(err)
	}
	response.Body.Close()
	if response.StatusCode != http.StatusOK {
		t.Fatalf("a request for the vault's own address was answered %d", response.StatusCode)
	}
	if host := <-got; host != request.Host {
		t.Fatalf("the vault heard it was asked for %q", host)
	}
}

func TestLiveSyncWebSocketsPassThrough(t *testing.T) {
	// Bitwarden's apps hold a WebSocket open at /notifications/hub to hear about changes made
	// elsewhere. Without it they still work, but only notice another device's change when synced
	// by hand.
	front := behindTheVaultPort(t, func(w http.ResponseWriter, r *http.Request) {
		if !strings.EqualFold(r.Header.Get("Upgrade"), "websocket") {
			http.Error(w, "expected a websocket", http.StatusBadRequest)
			return
		}
		conn, buffered, err := http.NewResponseController(w).Hijack()
		if err != nil {
			return
		}
		defer conn.Close()
		fmt.Fprint(buffered, "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n")
		buffered.Flush()
		echo := make([]byte, 4)
		if _, err := io.ReadFull(buffered, echo); err == nil {
			conn.Write(echo)
		}
	})

	conn, err := net.Dial("tcp", strings.TrimPrefix(front.URL, "http://"))
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	conn.SetDeadline(time.Now().Add(5 * time.Second))
	fmt.Fprintf(conn, "GET /notifications/hub?access_token=x HTTP/1.1\r\nHost: %s:%d\r\n"+
		"Upgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n",
		announced, vaultPort)
	reader := bufio.NewReader(conn)
	response, err := http.ReadResponse(reader, nil)
	if err != nil {
		t.Fatal(err)
	}
	if response.StatusCode != http.StatusSwitchingProtocols {
		t.Fatalf("the upgrade was answered %s", response.Status)
	}
	conn.Write([]byte("ping"))
	echo := make([]byte, 4)
	if _, err := io.ReadFull(reader, echo); err != nil || string(echo) != "ping" {
		t.Fatalf("nothing came back through the upgraded connection: %q, %v", echo, err)
	}
}

func TestTheVaultsAdminIsNeverCarried(t *testing.T) {
	// Vaultwarden's admin page and its API are behind a token only Uncloud holds, used from the
	// host itself. Through the tunnel there's nothing there for anybody, however the path is put.
	for _, p := range []string{"/admin", "/admin/", "//admin", "/ADMIN/users/overview", "/x/../admin",
		"/./admin/invite", "/admin/config/backup_db"} {
		if !under(p, vaultAdmin) {
			t.Errorf("%q would reach the vault's admin page", p)
		}
	}
	for _, p := range []string{"/", "/alive", "/api/config", "/identity/connect/token", "/administrator", "/notifications/hub"} {
		if under(p, vaultAdmin) {
			t.Errorf("%q would be refused, though it isn't the admin page", p)
		}
	}

	reached := make(chan string, 4)
	origin := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) { reached <- r.URL.Path }))
	defer origin.Close()
	target, _ := url.Parse(origin.URL)
	front := httptest.NewServer(refusing(vaultAdmin, carrier(target, announced)))
	defer front.Close()
	ask := func(p string) int {
		request, _ := http.NewRequest(http.MethodPost, front.URL+p, nil)
		request.Host = fmt.Sprintf("%s:%d", announced, vaultPort)
		response, err := http.DefaultClient.Do(request)
		if err != nil {
			t.Fatal(err)
		}
		response.Body.Close()
		return response.StatusCode
	}
	if status := ask("/admin/invite"); status != http.StatusNotFound {
		t.Errorf("the vault's admin API was answered %d through the tunnel", status)
	}
	select {
	case p := <-reached:
		t.Fatalf("%q reached the vault", p)
	default:
	}
	if status := ask("/api/accounts/prelogin"); status != http.StatusOK {
		t.Errorf("the vault's own API was answered %d", status)
	}
	<-reached
}

func TestUncloudReadsTheVaultAsAWholeAddress(t *testing.T) {
	// Vaultwarden builds its links from it, and Bitwarden's apps are told it, port and all.
	said := line("vault=https://%s:%d", announced, vaultPort)
	found := uncloudReadsVault.FindStringSubmatch(said)
	if found == nil {
		t.Fatalf("Uncloud cannot read the vault out of %q", said)
	}
	if want := fmt.Sprintf("https://%s:%d", announced, vaultPort); found[1] != want {
		t.Fatalf("Uncloud would tell people the vault is at %q, not %q", found[1], want)
	}
	if uncloudReadsVault.MatchString(line("url=https://%s", announced)) {
		t.Fatal("Uncloud would take its own address for the vault's")
	}
}
