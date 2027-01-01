package main

import (
	"bufio"
	"bytes"
	"context"
	"crypto/ed25519"
	"crypto/tls"
	"crypto/x509"
	"encoding/base64"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"sync"
	"time"

	"golang.org/x/crypto/acme"
	"golang.org/x/crypto/acme/autocert"

	"uncloud.life/uncloud-tunnel/greeting"
	"uncloud.life/uncloud-tunnel/record"
)

// ownPort is where the relay reaches this home for an address of its own: the last of the three Funnel opens.
const ownPort = 10000

// How many connections are carried at once, which is as many as the relay brings one home, and how many more may be about
// to say who they are. Those are counted apart, and the oldest gives way to a new one: the port is open to the whole
// internet, and somebody who opens connections and says nothing on them would otherwise keep the relay out.
const (
	mostCarried = 400
	mostWaiting = 400
)

// relayZone and relayKeys are Uncloud's relay: the name homes' records lead to, and who signs what it says. Each release
// knows the keys of its day, so a new one goes in beside the old, a release before the relay starts to use it.
const (
	relayZone = "go.uncloud.life"
	relayKeys = "6MGS8sxn23j3BI3VUWLt7cT9RjPlOsEXrg+cysGQV0g="
)

func keysFrom(text string) ([]ed25519.PublicKey, error) {
	var keys []ed25519.PublicKey
	for one := range strings.SplitSeq(text, ",") {
		if one = strings.TrimSpace(one); one == "" {
			continue
		}
		key, err := base64.StdEncoding.DecodeString(one)
		if err != nil || len(key) != ed25519.PublicKeySize {
			return nil, fmt.Errorf("%q isn't a relay's key", one)
		}
		keys = append(keys, key)
	}
	return keys, nil
}

// What's said of an address of the home's own, after "domain=" and before the address itself.
const (
	ownMissing     = "missing"     // it has no record
	ownDifferent   = "different"   // its record leads somewhere else
	ownStarting    = "starting"    // the record is right, and it's being given a certificate
	ownOn          = "on"          // it opens this Uncloud
	ownUnreachable = "unreachable" // the record is right, but it doesn't open, and that's being tried again
)

// ownAddress carries a second address to Uncloud: the household's own, such as cloud.smithfamily.com. Its DNS record
// leads to Uncloud's relay, which passes visitors on to ownPort here, still inside the encryption their browser
// started. That ends in this process, with a certificate kept in this home (docs/own-address.md).
//
// Uncloud says which address, and can change its mind, without the tunnel being opened again: whoever is changing it is
// likely here through the tunnel.
type ownAddress struct {
	home string // this home's ts.net name
	zone string
	say  func(state, name string)
	// Where its record leads now.
	find func(ctx context.Context, name string) (string, error)
	// The way in from the relay, opened once a record leads here.
	listen func() (net.Listener, error)
	keys   []ed25519.PublicKey
	origin *url.URL
	// Who issues certificates for an address, keeping them in this home.
	issuer func(name string) issuer
	// Whether the address, asked for as anybody would ask for it, comes back to this home.
	round func(ctx context.Context, name string, leaf []byte) error

	wait waits
}

type issuer interface {
	GetCertificate(*tls.ClientHelloInfo) (*tls.Certificate, error)
	TLSConfig() *tls.Config
}

// waits is how long between looks. Nobody's record is asked about more often than every few seconds, and a certificate
// is asked for rarely once it's been refused: Let's Encrypt allows five refusals an hour for a name.
type waits struct {
	missing, on, again time.Duration
	refused            []time.Duration
	// How long those being answered have to finish, once the address is let go of.
	finish time.Duration
}

var realWaits = waits{
	missing: 20 * time.Second, on: 5 * time.Minute, again: 30 * time.Second,
	refused: []time.Duration{time.Minute, 5 * time.Minute, 20 * time.Minute, time.Hour},
	finish:  5 * time.Second,
}

// asked is what Uncloud says to this program: an address to carry, or none, or to look again now.
type asked struct {
	name  string
	again bool
}

// listenTo reads what Uncloud asks for, one line each: "domain cloud.smithfamily.com", "domain" for none, and "check"
// to look now. Anything else is ignored, and so is its end, which an Uncloud that says nothing comes to at once.
func listenTo(in io.Reader, heard chan<- asked) {
	lines := bufio.NewScanner(in)
	for lines.Scan() {
		what, name, _ := strings.Cut(strings.TrimSpace(lines.Text()), " ")
		switch what {
		case "domain":
			heard <- asked{name: record.Tidy(strings.TrimSpace(name))}
		case "check":
			heard <- asked{again: true}
		}
	}
}

// run carries whichever address was asked for last, until ctx ends.
func (o *ownAddress) run(ctx context.Context, heard <-chan asked) {
	name, stop, look := "", func() {}, make(chan struct{}, 1)
	defer func() { stop() }()
	for {
		select {
		case <-ctx.Done():
			return
		case now := <-heard:
			if now.again {
				select {
				case look <- struct{}{}:
				default:
				}
				continue
			}
			if now.name == name {
				continue
			}
			// The last one is let go of first, since there's one port for whichever it is.
			stop()
			name, stop, look = now.name, func() {}, make(chan struct{}, 1)
			if !record.IsName(name) {
				continue
			}
			each, cancel := context.WithCancel(ctx)
			done := make(chan struct{})
			go func(name string, look <-chan struct{}) {
				defer close(done)
				o.keep(each, name, look)
			}(name, look)
			stop = func() { cancel(); <-done }
		}
	}
}

// keep looks after one address until ctx ends: waits for its record, gets its certificate, and goes on checking that
// it opens.
func (o *ownAddress) keep(ctx context.Context, name string, look <-chan struct{}) {
	said := ""
	say := func(state string) {
		if said != state && ctx.Err() == nil {
			said = state
			o.say(state, name)
		}
	}
	want, _ := record.For(o.home, o.zone)
	certificates := o.issuer(name)
	var carrying func()
	defer func() {
		if carrying != nil {
			carrying()
		}
	}()
	gone, refused, notBefore := 0, 0, time.Time{}
	var leaf []byte
	for ctx.Err() == nil {
		wait := o.wait.missing
		value, err := o.find(ctx, name)
		switch {
		case errors.Is(err, record.ErrMissing), errors.Is(err, record.ErrDifferent), err == nil && value != want:
			// One that was there is asked about twice before it's called gone: a name server can be wrong for a moment.
			if gone++; said == ownOn && gone < 2 {
				wait = o.wait.again
				break
			}
			if errors.Is(err, record.ErrMissing) {
				say(ownMissing)
			} else {
				say(ownDifferent)
			}
		case err != nil:
			note("couldn't look up %s: %v", name, err)
			// A DNS failure says nothing about the record. Keep advertising a previously working address only
			// if it still answers through the relay.
			if said != ownOn || o.round(ctx, name, leaf) != nil {
				say(ownUnreachable)
			}
			wait = o.wait.again
		default:
			gone = 0
			if said != ownOn && said != ownUnreachable {
				say(ownStarting)
			}
			if carrying == nil {
				if carrying, err = o.carry(ctx, name, certificates); err != nil {
					note("couldn't open the way in for %s: %v", name, err)
					say(ownUnreachable)
					wait = o.wait.again
					break
				}
			}
			if time.Now().Before(notBefore) {
				wait = time.Until(notBefore)
				break
			}
			cert, err := certified(ctx, certificates, name)
			if err != nil {
				if ctx.Err() != nil {
					return
				}
				wait = o.wait.refused[min(refused, len(o.wait.refused)-1)]
				refused, notBefore = refused+1, time.Now().Add(wait)
				note("%s wasn't given a certificate: %v", name, err)
				say(ownUnreachable)
				break
			}
			refused, notBefore = 0, time.Time{}
			leaf = cert.Certificate[0]
			if err := o.round(ctx, name, leaf); err != nil {
				if ctx.Err() != nil {
					return
				}
				// Once isn't enough to take it off people who are using it.
				if said == ownOn && o.round(after(ctx, o.wait.again), name, leaf) == nil {
					wait = o.wait.on
					break
				}
				note("%s doesn't come back here: %v", name, err)
				say(ownUnreachable)
				wait = o.wait.again
				break
			}
			say(ownOn)
			wait = o.wait.on
		}
		select {
		case <-ctx.Done():
		case <-look:
		case <-time.After(wait):
		}
	}
}

// after waits, and then is ctx.
func after(ctx context.Context, wait time.Duration) context.Context {
	select {
	case <-ctx.Done():
	case <-time.After(wait):
	}
	return ctx
}

// certified waits until name has a certificate, or ctx ends: asking for one can take minutes, and nobody who has moved on
// to another address waits for it.
func certified(ctx context.Context, certificates issuer, name string) (*tls.Certificate, error) {
	type result struct {
		cert *tls.Certificate
		err  error
	}
	got := make(chan result, 1)
	go func() {
		cert, err := certificates.GetCertificate(modern(name))
		got <- result{cert: cert, err: err}
	}()
	select {
	case issued := <-got:
		return issued.cert, issued.err
	case <-ctx.Done():
		return nil, ctx.Err()
	}
}

// modern is a browser of today asking for name, so the certificate fetched ahead of time is the one they'll be given.
func modern(name string) *tls.ClientHelloInfo {
	return &tls.ClientHelloInfo{
		ServerName:        name,
		CipherSuites:      []uint16{tls.TLS_AES_128_GCM_SHA256, tls.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256},
		SupportedCurves:   []tls.CurveID{tls.CurveP256, tls.X25519},
		SignatureSchemes:  []tls.SignatureScheme{tls.ECDSAWithP256AndSHA256},
		SupportedVersions: []uint16{tls.VersionTLS13, tls.VersionTLS12},
	}
}

// carry opens the way in from the relay for name, and answers with what closes it.
func (o *ownAddress) carry(ctx context.Context, name string, certificates issuer) (func(), error) {
	listener, err := o.listen()
	if err != nil {
		return nil, err
	}
	server := serving(carrier(o.origin, name))
	server.TLSConfig = certificates.TLSConfig()
	server.TLSConfig.MinVersion = tls.VersionTLS12
	server.ReadHeaderTimeout = 20 * time.Second
	server.IdleTimeout = 3 * time.Minute
	done := make(chan struct{})
	go func() {
		defer close(done)
		if err := server.ServeTLS(fromTheRelay(listener, o.keys, o.home, name, mostCarried, mostWaiting), "", ""); !errors.Is(err, http.ErrServerClosed) && ctx.Err() == nil {
			note("stopped carrying %s: %v", name, err)
		}
	}()
	return func() {
		// Nobody new is let in, but what's being answered is finished first: whoever let the address go may have asked
		// by it, and is waiting to hear that it's done.
		finishing, cancel := context.WithTimeout(context.Background(), o.wait.finish)
		defer cancel()
		if server.Shutdown(finishing) != nil {
			server.Close()
		}
		listener.Close()
		<-done
	}, nil
}

// fromTheRelay hands on only the connections that open with the relay's greeting for name, each saying it comes from
// the visitor. The port is open to the whole internet, and anything else there is turned away.
func fromTheRelay(listener net.Listener, keys []ed25519.PublicKey, home, name string, carried, waiting int) net.Listener {
	r := &relayed{Listener: listener, ready: make(chan net.Conn), closed: make(chan struct{})}
	room := make(chan struct{}, carried)
	door := &door{most: waiting}
	go func() {
		defer close(r.closed)
		for {
			conn, err := listener.Accept()
			if err != nil {
				r.err = err
				return
			}
			door.enter(conn)
			go func() {
				conn.SetDeadline(time.Now().Add(15 * time.Second))
				said, err := greeting.Read(conn, keys, home)
				if stillThere := door.leave(conn); !stillThere || err != nil || said.Name != name {
					conn.Close()
					return
				}
				select {
				case room <- struct{}{}:
				default:
					conn.Close()
					return
				}
				conn.SetDeadline(time.Time{})
				from := visitor{conn, &net.TCPAddr{IP: said.Visitor.Unmap().AsSlice()}, sync.OnceFunc(func() { <-room })}
				select {
				case r.ready <- from:
				case <-r.closed:
					from.Close()
				}
			}()
		}
	}()
	return r
}

type relayed struct {
	net.Listener
	ready  chan net.Conn
	closed chan struct{}
	err    error
}

func (r *relayed) Accept() (net.Conn, error) {
	select {
	case conn := <-r.ready:
		return conn, nil
	case <-r.closed:
		return nil, r.err
	}
}

type visitor struct {
	net.Conn
	from net.Addr
	gone func() // makes room for another
}

func (v visitor) RemoteAddr() net.Addr { return v.from }

func (v visitor) Close() error {
	defer v.gone()
	return v.Conn.Close()
}

// door is where connections wait that haven't said yet who they're from.
type door struct {
	most    int
	mu      sync.Mutex
	waiting []net.Conn // the oldest first
}

// enter takes in conn, and turns away the one that has waited longest if that's one too many.
func (d *door) enter(conn net.Conn) {
	d.mu.Lock()
	defer d.mu.Unlock()
	if d.waiting = append(d.waiting, conn); len(d.waiting) > d.most {
		// Closing one can take seconds, if whoever it is doesn't listen.
		go d.waiting[0].Close()
		d.waiting = slices.Delete(d.waiting, 0, 1)
	}
}

// leave says whether conn was still waiting, and not turned away.
func (d *door) leave(conn net.Conn) bool {
	d.mu.Lock()
	defer d.mu.Unlock()
	at := slices.Index(d.waiting, conn)
	if at >= 0 {
		d.waiting = slices.Delete(d.waiting, at, at+1)
	}
	return at >= 0
}

// letsEncrypt gets certificates from Let's Encrypt, which asks for name through the relay to see that it leads here,
// and keeps them in dir. It renews them itself, a month ahead.
func letsEncrypt(dir string) func(name string) issuer {
	return func(name string) issuer {
		return &autocert.Manager{
			Prompt: autocert.AcceptTOS, Cache: autocert.DirCache(dir), HostPolicy: autocert.HostWhitelist(name),
			Client: &acme.Client{UserAgent: "uncloud-tunnel"},
		}
	}
}

// roundTrip opens name through the relay and checks for this home's certificate. A previous home may still have a
// valid certificate for the same name while the relay is refreshing its route.
func roundTrip(relay string, roots *x509.CertPool) func(ctx context.Context, name string, leaf []byte) error {
	return func(ctx context.Context, name string, leaf []byte) error {
		ctx, cancel := context.WithTimeout(ctx, 30*time.Second)
		defer cancel()
		dialer := tls.Dialer{Config: &tls.Config{ServerName: name, RootCAs: roots, MinVersion: tls.VersionTLS12}}
		conn, err := dialer.DialContext(ctx, "tcp", relay)
		if err != nil {
			return err
		}
		defer conn.Close()
		peer := conn.(*tls.Conn).ConnectionState().PeerCertificates[0]
		if !bytes.Equal(peer.Raw, leaf) {
			return errors.New("the relay answered with another home's certificate")
		}
		return nil
	}
}
