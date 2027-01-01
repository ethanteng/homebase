// Command uncloud-tunnel carries one Uncloud to the public internet over Tailscale Funnel.
//
// It is a Tailscale node in its own right — the library, not the daemon — so nothing has to be
// installed on the host and nobody has to meet a command line. Uncloud runs it, reads these
// lines from its output, and stops it on the way out:
//
//	uncloud-tunnel: signin=https://login.tailscale.com/a/…   somebody has to allow this host, once
//	uncloud-tunnel: allow=https://login.tailscale.com/f/…    somebody has to allow Funnel, once
//	uncloud-tunnel: url=https://name.tailnet.ts.net          the address it now answers to
//	uncloud-tunnel: trouble=…                                why it is giving up, for a person
//	uncloud-tunnel: vault=https://name.tailnet.ts.net:8443   the password vault's address, with -vault
//	uncloud-tunnel: domain=on cloud.smithfamily.com          how an address of the home's own is doing (own.go)
//
// Everything else it prints goes to stderr, where Uncloud keeps the last of it to explain a
// failure with. The node's identity lives in -state, so neither yes is asked for again until
// Tailscale wants the host approved again: then it stops, and asks when it's next started.
//
// With -vault it carries a second service, the password vault, on port 8443 of the same name:
// one of the three ports Funnel opens (443, 8443 and 10000). A port of its own makes it an origin
// of its own, so the vault's pages and Uncloud's can't read each other's storage in a browser,
// and Bitwarden's apps reach it without meeting any of Uncloud's own rules about requests.
package main

import (
	"context"
	"crypto/tls"
	"flag"
	"fmt"
	"net"
	"net/http"
	"net/http/httputil"
	"net/url"
	"os"
	"os/signal"
	"path"
	"path/filepath"
	"strings"
	"syscall"
	"time"

	"tailscale.com/client/local"
	"tailscale.com/ipn"
	"tailscale.com/ipn/ipnstate"
	"tailscale.com/tailcfg"
	"tailscale.com/tsnet"

	"uncloud.life/uncloud-tunnel/record"
)

func main() {
	target := flag.String("target", "http://127.0.0.1:5210", "where Uncloud is listening")
	dir := flag.String("state", "", "directory holding this node's identity (required)")
	hostname := flag.String("hostname", "uncloud", "the name to ask the tailnet for")
	vault := flag.String("vault", "", "where the password vault is listening, to carry it on port 8443; empty leaves it closed")
	relay := flag.String("relay", relayZone, "the name addresses of a home's own lead to")
	relayKey := flag.String("relay-key", relayKeys, "the public keys that relay signs with, separated by commas")
	flag.Parse()

	keys, err := keysFrom(*relayKey)
	if err != nil {
		fail("uncloud-tunnel needs -relay-key to be a relay's public key: %v.", err)
	}
	if *dir == "" {
		fail("uncloud-tunnel needs -state, a directory it can keep this node's identity in.")
	}
	origin, err := url.Parse(*target)
	if err != nil || origin.Host == "" {
		fail("uncloud-tunnel needs -target to be a URL, not %q.", *target)
	}
	var vaultOrigin *url.URL
	if *vault != "" {
		if vaultOrigin, err = url.Parse(*vault); err != nil || vaultOrigin.Host == "" {
			fail("uncloud-tunnel needs -vault to be a URL, not %q.", *vault)
		}
	}
	// Only this user: the directory holds a key that is this host's place in the tailnet.
	if err := os.MkdirAll(*dir, 0o700); err != nil {
		fail("uncloud-tunnel couldn't make %s: %v", *dir, err)
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	server := &tsnet.Server{Dir: *dir, Hostname: *hostname, Logf: note}
	defer server.Close()
	if err := server.Start(); err != nil {
		fail("uncloud-tunnel couldn't start a Tailscale node: %v", err)
	}

	// Bringing the node up blocks until somebody has allowed it, which on a first run is a
	// person going to find their phone. Watching alongside is what lets Uncloud put the link
	// in front of them rather than leaving them at a hung startup.
	watch, watching := context.WithCancel(ctx)
	defer watching()
	go func() {
		client, err := server.LocalClient()
		if err != nil {
			note("uncloud-tunnel couldn't read its own status: %v", err)
			return
		}
		announced := ""
		for watch.Err() == nil {
			if status, err := client.Status(watch); err == nil {
				if status.BackendState == "Running" {
					return
				}
				if status.AuthURL != "" && status.AuthURL != announced {
					announced = status.AuthURL
					say("signin=%s", status.AuthURL)
				}
			}
			select {
			case <-watch.Done():
				return
			case <-time.After(500 * time.Millisecond):
			}
		}
	}()

	status, err := server.Up(ctx)
	if err != nil {
		fail("uncloud-tunnel couldn't bring this host onto the tailnet: %v", err)
	}
	watching()
	name := strings.TrimSuffix(status.Self.DNSName, ".")

	// Approval can also expire while we're waiting for someone to allow Funnel.
	go func() {
		said := ""
		if !signedOut(ctx, 10*time.Second, func(ctx context.Context) (string, error) {
			client, err := server.LocalClient()
			if err != nil {
				return "", err
			}
			status, err := client.StatusWithoutPeers(ctx)
			if err != nil {
				return "", err
			}
			// Report changes so a warning goes away if key expiry is turned off.
			if until := approvedUntil(status.Self); until != "" && until != said {
				said = until
				say("expires=%s", until)
			}
			return status.BackendState, nil
		}) {
			return
		}
		fail("Tailscale needs this host to be approved again, so %s can't be reached.", name)
	}()

	// Being on the tailnet is not yet being on the internet. Tailscale asks for that separately,
	// and asks a person for it, so it is put in front of them the same way the sign-in was rather
	// than failing here and retrying into the same wall for as long as anybody leaves it running.
	openToTheInternet(ctx, server, status)
	if ctx.Err() != nil {
		return
	}

	listener, err := server.ListenFunnel("tcp", ":443")
	if err != nil {
		fail("uncloud-tunnel brought %s onto the tailnet but couldn't open it to the internet: %v\n"+
			"Funnel has to be allowed for this tailnet, and HTTPS certificates turned on. "+
			"Both are in the Tailscale admin console, under Access controls and DNS.", name, err)
	}
	defer listener.Close()

	if err := certify(ctx, server, name); err != nil {
		if ctx.Err() != nil {
			return
		}
		fail("uncloud-tunnel opened %s to the internet but Tailscale hasn't issued it a certificate: %v\n"+
			"Nobody can open it until there is one. HTTPS certificates have to be turned on for this "+
			"tailnet, in the Tailscale admin console under DNS.", name, err)
	}

	// Only once it is actually carrying traffic, because Uncloud answers to this name from the
	// moment it hears it.
	say("url=https://%s", name)

	if vaultOrigin != nil {
		openVault(ctx, server, name, vaultOrigin)
	}

	// Without a key there's no telling the relay from anybody else, so there's no address but this one.
	if value, ok := record.For(name, *relay); ok && len(keys) > 0 {
		own := &ownAddress{
			home: name, zone: *relay, origin: origin, keys: keys, wait: realWaits,
			say: func(state, name string) { say("domain=%s %s", state, name) },
			find: func(ctx context.Context, name string) (string, error) {
				return record.Finder{}.Value(ctx, name, *relay)
			},
			listen: func() (net.Listener, error) {
				return server.ListenFunnel("tcp", fmt.Sprintf(":%d", ownPort), tsnet.FunnelOnly())
			},
			issuer: letsEncrypt(filepath.Join(*dir, "own-address")),
			round:  roundTrip(net.JoinHostPort(value, "443"), nil),
		}
		heard := make(chan asked)
		go listenTo(os.Stdin, heard)
		go own.run(ctx, heard)
	}

	carry := serving(carrier(origin, name))
	go func() {
		<-ctx.Done()
		carry.Close()
	}()
	if err := carry.Serve(listener); err != nil && ctx.Err() == nil {
		fail("uncloud-tunnel stopped carrying traffic: %v", err)
	}
}

// vaultPort is where the password vault is reached: the same name as Uncloud, on the other port
// Funnel will open that people's networks generally let through.
const vaultPort = 8443

// openVault carries the password vault on vaultPort, under the certificate certify already got
// for name. Uncloud doesn't depend on it, so a vault that can't be opened is noted rather than
// taking everybody's files offline with it.
//
// The vault is carried as Uncloud is: only requests for name, told where the client really is.
// Vaultwarden reads that from X-Forwarded-For when told to (IP_HEADER), for its own sign-in
// throttle. WebSocket upgrades, which Bitwarden's apps use to hear about changes, pass straight
// through. Its admin page and API are not carried at all: they're Uncloud's, reached from the
// host itself.
func openVault(ctx context.Context, server *tsnet.Server, name string, origin *url.URL) {
	listener, err := server.ListenFunnel("tcp", fmt.Sprintf(":%d", vaultPort))
	if err != nil {
		note("uncloud-tunnel couldn't open the password vault to the internet on port %d: %v", vaultPort, err)
		return
	}
	carry := serving(refusing(vaultAdmin, carrier(origin, name)))
	go func() {
		<-ctx.Done()
		carry.Close()
		listener.Close()
	}()
	go func() {
		if err := carry.Serve(listener); err != nil && ctx.Err() == nil {
			note("uncloud-tunnel stopped carrying the password vault: %v", err)
		}
	}()
	say("vault=https://%s:%d", name, vaultPort)
}

// vaultAdmin is where Vaultwarden serves its admin page and the API behind it. Its token is
// Uncloud's alone, and Uncloud uses it over loopback, so from outside there's nothing there for
// anybody: refusing it outright means nobody gets to guess at the token.
const vaultAdmin = "/admin"

// refusing answers 404 to anything under prefix, however its path is written, and hands the rest
// to next.
func refusing(prefix string, next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if under(r.URL.Path, prefix) {
			http.NotFound(w, r)
			return
		}
		next.ServeHTTP(w, r)
	})
}

// under reports whether p is prefix or inside it once it's read as a server might read it: with
// dot segments resolved and empty ones dropped, so "//admin" and "/x/../admin" are /admin, and in
// any case, so a server that matched paths without it is refused too.
func under(p, prefix string) bool {
	clean := strings.ToLower(path.Clean("/" + p))
	return clean == prefix || strings.HasPrefix(clean, prefix+"/")
}

// carrier hands what arrives through the tunnel to Uncloud at origin, on this machine, telling it
// what the browser asked for and from where.
//
// Only requests for name, the address announced, are carried. Uncloud tells somebody arriving
// through the tunnel from somebody at the computer by the name they asked for, since the tunnel
// reaches it over loopback as they would. Anybody can put any name in a request, so one that came
// through here asking for 127.0.0.1 would otherwise be taken for somebody at the host: allowed to
// make the first account on a host with none, and counted against the throttle of everybody who is.
// Browsers following the address always ask for it.
func carrier(origin *url.URL, name string) http.Handler {
	proxy := &httputil.ReverseProxy{Rewrite: func(r *httputil.ProxyRequest) {
		r.SetURL(origin)
		// The name the browser asked for, not the loopback address behind it: Uncloud answers
		// to its public name and refuses everything else.
		r.Out.Host = r.In.Host
		// TLS ended here, at this process, on this machine — Tailscale's relays carried bytes
		// they could not read. Uncloud is told so, or it would refuse every sign-in as
		// cross-site against the https:// origin the browser sent.
		r.Out.Header.Set("X-Forwarded-Proto", "https")
		r.Out.Header.Del("X-Forwarded-Host")
		// Set from the connection and never appended to what arrived: a client's own claim
		// about its address would otherwise let anybody spend somebody else's sign-in throttle,
		// or dodge their own.
		client, _ := r.In.Context().Value(clientKey{}).(string)
		if client == "" {
			client, _, _ = net.SplitHostPort(r.In.RemoteAddr)
		}
		if client != "" {
			r.Out.Header.Set("X-Forwarded-For", client)
		} else {
			r.Out.Header.Del("X-Forwarded-For")
		}
	}}
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !asksFor(r.Host, name) {
			http.Error(w, "This address only answers to "+name+".", http.StatusMisdirectedRequest)
			return
		}
		proxy.ServeHTTP(w, r)
	})
}

// asksFor reports whether host, as a request gave it, is name: whatever the port, the case, or a
// trailing dot.
func asksFor(host, name string) bool {
	if bare, _, err := net.SplitHostPort(host); err == nil {
		host = bare
	}
	return strings.EqualFold(strings.TrimSuffix(host, "."), name)
}

// approvedUntil reports the key expiry from the tailnet. Without a network map, Tailscale can
// still supply a Self status with local information, but it has no key expiry information.
func approvedUntil(self *ipnstate.PeerStatus) string {
	if self == nil || !self.InNetworkMap {
		return ""
	}
	if self.KeyExpiry == nil || self.KeyExpiry.IsZero() {
		return "never"
	}
	return self.KeyExpiry.UTC().Format(time.RFC3339)
}

// signedOut waits until Tailscale wants this host approved again, and reports whether it does: false
// when ctx ended first. That happens when the node's key expires, 180 days after it was approved
// unless the tailnet says otherwise, and when somebody removes the machine in Tailscale.
//
// Nothing else says so. The listener stays open and simply never hears from anybody again, so Uncloud
// would go on calling a dead address on. Ending here has Uncloud open the tunnel again, and a tunnel
// that starts with no sign-in asks for one.
//
// Twice in a row, so a state read in passing doesn't take everybody's way in down.
func signedOut(ctx context.Context, every time.Duration, state func(context.Context) (string, error)) bool {
	wanted := 0
	for {
		select {
		case <-ctx.Done():
			return false
		case <-time.After(every):
		}
		read, cancel := context.WithTimeout(ctx, every)
		now, err := state(read)
		cancel()
		switch {
		case err != nil:
			// Not an answer either way.
		case now == ipn.NeedsLogin.String():
			if wanted++; wanted == 2 {
				return true
			}
		default:
			wanted = 0
		}
	}
}

type clientKey struct{}

// serving is the server in front of a carrier, which notes where each connection really came from
// for carrier to pass on.
func serving(handler http.Handler) *http.Server {
	return &http.Server{Handler: handler, ConnContext: func(ctx context.Context, c net.Conn) context.Context {
		return context.WithValue(ctx, clientKey{}, clientOf(c))
	}}
}

// clientOf is the address a connection came from. Funnel brings each one in through a relay of
// Tailscale's, so the connection's own remote address is the relay's: the same for everybody that
// relay carries, which would put them all in one sign-in throttle, where a stranger's wrong
// guesses lock the household out. Where the client really is, Funnel says in the FunnelConn
// under the TLS.
func clientOf(c net.Conn) string {
	if t, ok := c.(*tls.Conn); ok {
		c = t.NetConn()
	}
	if f, ok := c.(*ipn.FunnelConn); ok && f.Src.IsValid() {
		return f.Src.Addr().Unmap().String()
	}
	if host, _, err := net.SplitHostPort(c.RemoteAddr().String()); err == nil {
		return host
	}
	return ""
}

// funnelNeeds is what a tailnet has to have said yes to before Tailscale will carry this node's
// traffic in from the public internet: a certificate for the name, and permission for this node
// to use Funnel at all. Neither is on for a tailnet nobody has asked, which is why a host that
// signed in perfectly well can still have nowhere to be reached at.
var funnelNeeds = []tailcfg.NodeCapability{tailcfg.CapabilityHTTPS, tailcfg.NodeAttrFunnel}

func allowedOut(self *ipnstate.PeerStatus) bool {
	if self == nil {
		return false
	}
	for _, need := range funnelNeeds {
		if !self.HasCap(need) {
			return false
		}
	}
	return true
}

// openToTheInternet gets the tailnet's permission for this node to use Funnel, asking a person
// for it when it has not been given. Tailscale hands back a link that turns both settings on at
// once, which is the same shape as the sign-in: put it in front of somebody and wait. The wait
// has no deadline, because what is being waited on is a person.
//
// It returns without the permission rather than failing when Tailscale won't say how to get it —
// an older control server, or an account that cannot change this tailnet. ListenFunnel then
// refuses in its own words, which name what is missing and where it is set.
func openToTheInternet(ctx context.Context, server *tsnet.Server, status *ipnstate.Status) {
	if allowedOut(status.Self) {
		return
	}
	client, err := server.LocalClient()
	if err != nil {
		note("couldn't read this node's own status: %v", err)
		return
	}
	info, err := client.QueryFeature(ctx, "funnel")
	if err != nil {
		note("couldn't ask Tailscale how to turn Funnel on: %v", err)
		return
	}
	if info.Complete {
		return
	}
	if info.Text != "" {
		note("%s", info.Text)
	}
	if info.URL == "" {
		note("Tailscale offered no link for turning Funnel on for this tailnet")
		return
	}
	say("allow=%s", info.URL)

	// Asked for again rather than waited on through the notification bus: one missed notification
	// would leave this hanging on something that had already happened, and asking every couple of
	// seconds costs nothing while somebody is out of the room.
	for {
		select {
		case <-ctx.Done():
			return
		case <-time.After(2 * time.Second):
		}
		if now, err := client.StatusWithoutPeers(ctx); err == nil && allowedOut(now.Self) {
			return
		}
	}
}

// certify gets name's certificate before anybody is told the name. Tailscale issues it the first
// time it is asked for, which on a tailnet that has only just turned HTTPS on takes a while, and a
// browser that arrives first is dropped mid-handshake with nothing to say why. Fetched here it is
// kept on disk, where every handshake after reads it from.
//
// Asked for again until it comes, and given up on only after long enough that something is really
// wrong — Uncloud waits a while longer than this for the address, so it hears the reason.
func certify(ctx context.Context, server *tsnet.Server, name string) error {
	client, err := server.LocalClient()
	if err != nil {
		return err
	}
	deadline := time.Now().Add(150 * time.Second)
	for {
		attempt, done := context.WithTimeout(ctx, 60*time.Second)
		_, _, err := client.CertPair(attempt, name)
		done()
		if err == nil {
			return nil
		}
		if ctx.Err() != nil {
			return ctx.Err()
		}
		wait := 10 * time.Second
		if after, limited := local.RateLimitRetryAfter(err); limited {
			wait = after
		}
		if time.Now().Add(wait).After(deadline) {
			return err
		}
		note("still waiting for a certificate for %s: %v", name, err)
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-time.After(wait):
		}
	}
}

// line composes one of the things Uncloud reads. Its shape is a contract with
// the Builtin patterns on RemoteAccessOptions, which read the address, the two links and the
// parting words out of it; main_test.go holds both sides to the same patterns, because a
// disagreement here is a host answering to a name no browser ever sends.
func line(format string, args ...any) string {
	return "uncloud-tunnel: " + fmt.Sprintf(format, args...)
}

// say is for the lines Uncloud reads. Everything else is note.
func say(format string, args ...any) {
	fmt.Fprintln(os.Stdout, line(format, args...))
}

func note(format string, args ...any) {
	fmt.Fprintf(os.Stderr, strings.TrimSuffix(format, "\n")+"\n", args...)
}

// fail says why, twice: once to stderr for whoever reads the host's log, and once as a line
// Uncloud can put in front of the person looking at the settings panel. They are the reason this
// is not carrying traffic, and "trying again" on its own has never told anybody anything.
func fail(format string, args ...any) {
	trouble := fmt.Sprintf(format, args...)
	note("%s", trouble)
	// One line, because that is what Uncloud reads; Fields flattens the wrapping as well as the
	// newlines, so the sentences arrive whole.
	say("trouble=%s", strings.Join(strings.Fields(trouble), " "))
	os.Exit(1)
}
