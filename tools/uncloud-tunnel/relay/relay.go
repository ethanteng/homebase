// Package relay is the public half of an address of somebody's own (docs/own-address.md): what cloud.smithfamily.com
// leads to, which passes every visitor on to that household's Uncloud through the tunnel it already has.
//
// Tailscale's Funnel only answers to ts.net names, so something else has to answer to the household's. This does, and
// can't read any of it: it takes the name from the front of a connection, the one part that isn't encrypted, and
// passes the rest on as it came. The certificate for the name is the home's own, and never leaves it.
//
// It keeps nothing. Where a name goes is in its own DNS record, and whether a home may use this at all is in the zone's:
// a home whose name isn't there has nowhere for its record to lead.
package relay

import (
	"bytes"
	"context"
	"crypto/ed25519"
	"crypto/tls"
	"crypto/x509"
	"errors"
	"io"
	"log"
	"net"
	"net/http"
	"net/netip"
	"sync"
	"time"

	"uncloud.life/uncloud-tunnel/greeting"
	"uncloud.life/uncloud-tunnel/record"
)

// homePort is where a home's tunnel listens for the relay: the last of the three ports Funnel opens, since Uncloud
// has 443 and its password vault 8443.
const homePort = "10000"

// How much one relay carries at once: in all, for one home, and for one visitor. Browsers put everything on a
// connection or two, so a household is nowhere near these, and one that's being flooded leaves room for the rest.
const (
	mostInAll     = 2000
	mostToAHome   = 400
	mostToVisitor = 100
)

// Relay passes visitors on to homes. It has no certificate for anybody's address, so it can't read what it passes.
type Relay struct {
	// Zone is the name homes' records lead to, such as go.uncloud.life.
	Zone string
	// Key signs what homes are told.
	Key ed25519.PrivateKey
	// Find reads the records.
	Find record.Finder

	// Where a home is and who may vouch for it. Only tests set them.
	Dial  func(ctx context.Context, home string) (net.Conn, error)
	Roots *x509.CertPool

	routes routes
	open   counted
}

// Serve passes on everybody who arrives at listener, until it's closed.
func (r *Relay) Serve(listener net.Listener) error {
	for {
		visitor, err := listener.Accept()
		if errors.Is(err, net.ErrClosed) {
			return err
		}
		if err != nil {
			// Out of something, most likely: whoever's already on goes on, and there's room again when they leave.
			log.Printf("couldn't take a visitor: %v", err)
			time.Sleep(100 * time.Millisecond)
			continue
		}
		go r.carry(visitor)
	}
}

func (r *Relay) carry(arrived net.Conn) {
	visitor, ok := arrived.(halfCloser)
	if !ok {
		arrived.Close()
		return
	}
	defer visitor.Close()
	at, err := netip.ParseAddrPort(arrived.RemoteAddr().String())
	if err != nil {
		return
	}
	from := at.Addr().Unmap()
	leave, ok := r.open.enter("", mostInAll, "from "+from.String(), mostToVisitor)
	if !ok {
		return
	}
	defer leave()

	arrived.SetReadDeadline(time.Now().Add(10 * time.Second))
	name, hello, err := asked(arrived)
	if err != nil {
		return // Somebody trying the port, not a browser.
	}
	arrived.SetReadDeadline(time.Time{})

	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
	defer cancel()
	home, err := r.homeOf(ctx, name)
	if err != nil {
		return // Not a name with a home. Nothing's said of it, or anybody trying names could fill the log.
	}
	leaveHome, ok := r.open.enter("to "+home, mostToAHome)
	if !ok {
		log.Printf("%s has as many visitors as one home can", home)
		return
	}
	defer leaveHome()
	inside, err := r.reach(ctx, home)
	if err != nil {
		log.Printf("couldn't reach %s: %v", home, err)
		return
	}
	defer inside.Close()
	if err := greeting.Write(inside, r.Key, greeting.Greeting{Home: home, Name: record.Tidy(name), Visitor: from}); err != nil {
		return
	}
	splice(visitor, inside, hello)
}

// homeOf is the home name's record leads to.
func (r *Relay) homeOf(ctx context.Context, name string) (string, error) {
	name = record.Tidy(name)
	if !record.IsName(name) {
		return "", record.ErrMissing
	}
	return r.routes.get(ctx, name, func(ctx context.Context) (string, error) {
		value, err := r.Find.Value(ctx, name, r.Zone)
		if err != nil {
			return "", err
		}
		home, ok := record.Home(value, r.Zone)
		if !ok {
			return "", record.ErrDifferent
		}
		return home, nil
	})
}

// reach opens a connection to a home's tunnel, sure that it's that home: its ts.net certificate says so.
func (r *Relay) reach(ctx context.Context, home string) (*tls.Conn, error) {
	dial := r.Dial
	if dial == nil {
		dial = func(ctx context.Context, home string) (net.Conn, error) {
			return (&net.Dialer{Timeout: 10 * time.Second}).DialContext(ctx, "tcp", net.JoinHostPort(home, homePort))
		}
	}
	conn, err := dial(ctx, home)
	if err != nil {
		return nil, err
	}
	inside := tls.Client(conn, &tls.Config{ServerName: home, RootCAs: r.Roots, MinVersion: tls.VersionTLS12})
	if err := inside.HandshakeContext(ctx); err != nil {
		conn.Close()
		return nil, err
	}
	return inside, nil
}

// OnToHTTPS sends http:// visitors to https://, when it's a home they're after. Asked for the relay itself, it says
// it's there, for whatever watches it.
func (r *Relay) OnToHTTPS() http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, q *http.Request) {
		name := q.Host
		if bare, _, err := net.SplitHostPort(name); err == nil {
			name = bare
		}
		name = record.Tidy(name)
		if name == record.Tidy(r.Zone) {
			io.WriteString(w, "Uncloud's relay\n")
			return
		}
		if _, err := r.homeOf(q.Context(), name); err != nil {
			http.NotFound(w, q)
			return
		}
		// Temporary, so a browser doesn't remember it after the address has become something else.
		http.Redirect(w, q, "https://"+name+q.URL.RequestURI(), http.StatusTemporaryRedirect)
	})
}

type halfCloser interface {
	io.ReadWriteCloser
	CloseWrite() error
}

// splice passes bytes both ways until both sides have finished, telling each when the other has no more to say.
func splice(visitor, home halfCloser, hello []byte) {
	done := make(chan struct{})
	go func() {
		defer close(done)
		pass(home, visitor, io.MultiReader(bytes.NewReader(hello), visitor))
	}()
	pass(visitor, home, home)
	<-done
}

func pass(to, from halfCloser, read io.Reader) {
	if _, err := io.Copy(to, read); err != nil || to.CloseWrite() != nil {
		to.Close()
		from.Close()
	}
}

var errHeard = errors.New("heard enough")

// asked reads the name out of a visitor's first message, and hands back every byte it read to get it, to be passed on
// as they were. The TLS library does the reading; what it's given can't be written to, so nothing is ever said back.
func asked(visitor net.Conn) (string, []byte, error) {
	var heard bytes.Buffer
	name, got := "", false
	err := tls.Server(listening{Conn: visitor, from: io.TeeReader(io.LimitReader(visitor, 64<<10), &heard)}, &tls.Config{
		GetConfigForClient: func(hello *tls.ClientHelloInfo) (*tls.Config, error) {
			name, got = hello.ServerName, true
			return nil, errHeard
		},
	}).Handshake()
	if !got {
		return "", nil, err
	}
	return name, heard.Bytes(), nil
}

type listening struct {
	net.Conn
	from io.Reader
}

func (l listening) Read(p []byte) (int, error)  { return l.from.Read(p) }
func (l listening) Write(p []byte) (int, error) { return len(p), nil }
func (l listening) Close() error                { return nil }

// counted is how many connections are open, by what they're counted under.
type counted struct {
	mu   sync.Mutex
	open map[string]int
}

// enter counts one more under each of a list of keys, each followed by the most it may have, or none of them if any is
// full. What it hands back counts it out again.
func (c *counted) enter(pairs ...any) (func(), bool) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.open == nil {
		c.open = map[string]int{}
	}
	for i := 0; i < len(pairs); i += 2 {
		if c.open[pairs[i].(string)] >= pairs[i+1].(int) {
			return nil, false
		}
	}
	for i := 0; i < len(pairs); i += 2 {
		c.open[pairs[i].(string)]++
	}
	return func() {
		c.mu.Lock()
		defer c.mu.Unlock()
		for i := 0; i < len(pairs); i += 2 {
			key := pairs[i].(string)
			if c.open[key]--; c.open[key] == 0 {
				delete(c.open, key)
			}
		}
	}, true
}

// How long a record is gone by before it's read again: a while when it led somewhere, and hardly at all when it didn't,
// since somebody is likely adding it. When the name server can't be asked, what it last said stands for a day.
const (
	knownFor   = 5 * time.Minute
	missingFor = 5 * time.Second
	keptFor    = 24 * time.Hour
	mostKnown  = 20_000
	mostAsking = 50
)

// routes remembers where names lead.
type routes struct {
	mu     sync.Mutex
	known  map[string]*route
	asking int
	now    func() time.Time
}

type route struct {
	home  string
	err   error
	until time.Time
	// When it was last known to lead to home.
	seen time.Time
	// Closed once whoever is asking has an answer, and nil while nobody is.
	busy chan struct{}
}

func (r *routes) time() time.Time {
	if r.now != nil {
		return r.now()
	}
	return time.Now()
}

func (r *routes) get(ctx context.Context, name string, look func(context.Context) (string, error)) (string, error) {
	for {
		r.mu.Lock()
		if r.known == nil {
			r.known = map[string]*route{}
		}
		one := r.known[name]
		if one != nil && one.busy == nil && r.time().Before(one.until) {
			defer r.mu.Unlock()
			return one.home, one.err
		}
		if one != nil && one.busy != nil {
			busy := one.busy
			r.mu.Unlock()
			select {
			case <-busy:
				continue
			case <-ctx.Done():
				return "", ctx.Err()
			}
		}
		if r.asking >= mostAsking {
			defer r.mu.Unlock()
			if one != nil && one.home != "" && r.time().Sub(one.seen) < keptFor {
				return one.home, nil
			}
			return "", errors.New("too many names at once")
		}
		if one == nil {
			r.makeRoom()
			one = &route{}
			r.known[name] = one
		}
		busy := make(chan struct{})
		one.busy = busy
		r.asking++
		r.mu.Unlock()

		home, err := look(ctx)

		r.mu.Lock()
		defer r.mu.Unlock()
		now := r.time()
		switch {
		case err == nil:
			one.home, one.err, one.until, one.seen = home, nil, now.Add(knownFor), now
		case errors.Is(err, record.ErrMissing), errors.Is(err, record.ErrDifferent):
			one.home, one.err, one.until = "", err, now.Add(missingFor)
		case one.home != "" && now.Sub(one.seen) < keptFor:
			one.err, one.until = nil, now.Add(missingFor)
		default:
			one.home, one.err, one.until = "", err, now.Add(missingFor)
		}
		one.busy = nil
		r.asking--
		close(busy)
		return one.home, one.err
	}
}

// makeRoom forgets what's out of date once there's a lot of it, and then anything, so names made up to fill it can't.
func (r *routes) makeRoom() {
	if len(r.known) < mostKnown {
		return
	}
	for name, one := range r.known {
		if one.busy == nil && one.home == "" {
			delete(r.known, name)
		}
	}
	for name, one := range r.known {
		if len(r.known) < mostKnown {
			return
		}
		if one.busy == nil {
			delete(r.known, name)
		}
	}
}
