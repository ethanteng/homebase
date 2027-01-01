// Package record reads the one DNS record that gives a home an address of its own: a CNAME from the address to a name
// under the relay's zone that says which home it is. cloud.smithfamily.com → uncloud.tail1234.go.uncloud.life is
// uncloud.tail1234.ts.net.
//
// The record is all there is. The relay keeps no list, so there's nothing to register, nothing to lose, and no way for
// one home to claim a name another has: whoever can change the domain's DNS decides, and nobody else.
package record

import (
	"context"
	"errors"
	"io"
	"math/rand/v2"
	"net"
	"net/netip"
	"strings"
	"time"

	"golang.org/x/net/dns/dnsmessage"
)

const tailnets = ".ts.net"

// For is the value a home's record has: where the relay for zone is, saying whose home it is.
func For(home, zone string) (string, bool) {
	labels, ok := strings.CutSuffix(Tidy(home), tailnets)
	if !ok || !twoLabels(labels) {
		return "", false
	}
	return labels + "." + Tidy(zone), true
}

// Home is the ts.net name a record's value stands for.
func Home(value, zone string) (string, bool) {
	labels, ok := strings.CutSuffix(Tidy(value), "."+Tidy(zone))
	if !ok || !twoLabels(labels) {
		return "", false
	}
	return labels + tailnets, true
}

// twoLabels is a computer's name and its tailnet's, and nothing that could be read as anything else.
func twoLabels(name string) bool {
	return strings.Count(name, ".") == 1 && IsName(name)
}

// Tidy is a name as it's compared: in lower case, without the dot that can end it.
func Tidy(name string) string { return strings.ToLower(strings.TrimSuffix(name, ".")) }

// IsName is whether name could be a host's, with at least one dot in it.
func IsName(name string) bool {
	if len(name) > 253 || !strings.Contains(name, ".") {
		return false
	}
	for label := range strings.SplitSeq(name, ".") {
		if label == "" || len(label) > 63 || label[0] == '-' || label[len(label)-1] == '-' {
			return false
		}
		for _, c := range []byte(label) {
			if (c < 'a' || c > 'z') && (c < '0' || c > '9') && c != '-' {
				return false
			}
		}
	}
	return true
}

var (
	// ErrMissing is a name with no record at all.
	ErrMissing = errors.New("there's no record")
	// ErrDifferent is a name whose record isn't a CNAME, or never ends.
	ErrDifferent = errors.New("the record is something else")
)

// Finder looks records up. It asks the domain's own name servers rather than the nearest resolver, which remembers for
// as long as an hour that a record wasn't there: somebody who has just added one would be told it still isn't.
type Finder struct {
	// Servers is where a zone's own name servers are; the real ones when nil. Only tests set it.
	Servers func(ctx context.Context, zone string) ([]string, error)
}

// Value follows name's CNAMEs until one is under zone, and answers with that.
func (f Finder) Value(ctx context.Context, name, zone string) (string, error) {
	name = Tidy(name)
	for range 5 {
		if !IsName(name) {
			return "", ErrDifferent
		}
		next, err := f.next(ctx, name)
		if err != nil {
			return "", err
		}
		if strings.HasSuffix(next, "."+Tidy(zone)) {
			return next, nil
		}
		name = next
	}
	return "", ErrDifferent
}

// next is where name's CNAME leads.
func (f Finder) next(ctx context.Context, name string) (string, error) {
	servers, err := f.servers(ctx, name)
	if err != nil {
		return "", err
	}
	// A name server that has handed part of its zone to others says whose it is, once or twice at most.
	for range 4 {
		said, err := first(ctx, servers, name)
		if err != nil {
			return "", err
		}
		if said.to != "" {
			return said.to, nil
		}
		if len(said.ask) == 0 {
			if said.exists {
				return "", ErrDifferent
			}
			return "", ErrMissing
		}
		if servers, err = f.addresses(ctx, said.ask); err != nil {
			return "", err
		}
	}
	return "", errors.New("its name servers only name others")
}

// servers is the name servers for the zone name is in. The name itself is never asked about: a resolver told it isn't
// there yet would go on saying so to everybody in the house.
func (f Finder) servers(ctx context.Context, name string) ([]string, error) {
	look := f.Servers
	if look == nil {
		look = f.real
	}
	err := error(ErrMissing)
	for zone := name; ; {
		_, parent, more := strings.Cut(zone, ".")
		if !more || !strings.Contains(parent, ".") {
			return nil, err
		}
		zone = parent
		var found []string
		if found, err = look(ctx, zone); err == nil && len(found) > 0 {
			return found, nil
		}
		// A zone that doesn't exist is a domain nobody has, or a name inside one that does.
		if missing := (*net.DNSError)(nil); err == nil || errors.As(err, &missing) && missing.IsNotFound {
			err = ErrMissing
			continue
		}
		return nil, err
	}
}

func (f Finder) real(ctx context.Context, zone string) ([]string, error) {
	found, err := net.DefaultResolver.LookupNS(ctx, zone+".")
	if err != nil {
		return nil, err
	}
	var names []string
	for _, server := range found {
		names = append(names, server.Host)
	}
	return f.addresses(ctx, names)
}

func (f Finder) addresses(ctx context.Context, names []string) ([]string, error) {
	var addresses []string
	err := errors.New("its name servers have no address")
	for _, name := range names {
		found, problem := net.DefaultResolver.LookupNetIP(ctx, "ip", name)
		if problem != nil {
			err = problem
			continue
		}
		for _, address := range found {
			// A domain's owner says where its name servers are, so nothing inside this network is asked on their word.
			if address = address.Unmap(); address.IsGlobalUnicast() && !address.IsPrivate() {
				addresses = append(addresses, netip.AddrPortFrom(address, 53).String())
			}
		}
		if len(addresses) >= 4 {
			break
		}
	}
	if len(addresses) == 0 {
		return nil, err
	}
	return addresses, nil
}

// answer is what a name server said about a name.
type answer struct {
	to     string
	exists bool
	ask    []string
}

func first(ctx context.Context, servers []string, name string) (answer, error) {
	err := errors.New("nobody to ask")
	for _, server := range servers {
		var said answer
		if said, err = query(ctx, server, name); err == nil {
			return said, nil
		}
		if ctx.Err() != nil {
			break
		}
	}
	return answer{}, err
}

func query(ctx context.Context, server, name string) (answer, error) {
	said, cut, err := over(ctx, "udp", server, name)
	if cut {
		said, _, err = over(ctx, "tcp", server, name)
	}
	return said, err
}

// over asks one server by one network, and says whether what came was cut short.
func over(ctx context.Context, network, server, name string) (answer, bool, error) {
	ctx, cancel := context.WithTimeout(ctx, 3*time.Second)
	defer cancel()
	asked, err := dnsmessage.NewName(name + ".")
	if err != nil {
		return answer{}, false, err
	}
	message := dnsmessage.Message{
		Header: dnsmessage.Header{ID: uint16(rand.Uint32()), RecursionDesired: true},
		// Asked for as an address, so a server with a CNAME says so, and one with anything else says it has that.
		Questions: []dnsmessage.Question{{Name: asked, Type: dnsmessage.TypeA, Class: dnsmessage.ClassINET}},
	}
	packed, err := message.Pack()
	if err != nil {
		return answer{}, false, err
	}
	conn, err := (&net.Dialer{}).DialContext(ctx, network, server)
	if err != nil {
		return answer{}, false, err
	}
	defer conn.Close()
	deadline, _ := ctx.Deadline()
	conn.SetDeadline(deadline)
	// On TCP each message has its length before it.
	if network == "tcp" {
		packed = append([]byte{byte(len(packed) >> 8), byte(len(packed))}, packed...)
	}
	if _, err := conn.Write(packed); err != nil {
		return answer{}, false, err
	}
	for {
		heard, err := receive(conn, network)
		if err != nil {
			return answer{}, false, err
		}
		var said dnsmessage.Message
		if said.Unpack(heard) != nil || said.ID != message.ID || !said.Response || len(said.Questions) != 1 ||
			!strings.EqualFold(said.Questions[0].Name.String(), asked.String()) {
			if network == "tcp" {
				return answer{}, false, errors.New("that wasn't an answer")
			}
			continue // Somebody else's, or made up. The deadline ends this.
		}
		if said.Truncated && network == "udp" {
			return answer{}, true, nil
		}
		return read(said, asked.String())
	}
}

func receive(conn net.Conn, network string) ([]byte, error) {
	heard := make([]byte, 4096)
	if network == "udp" {
		n, err := conn.Read(heard)
		return heard[:n], err
	}
	var size [2]byte
	if _, err := io.ReadFull(conn, size[:]); err != nil {
		return nil, err
	}
	heard = make([]byte, int(size[0])<<8|int(size[1]))
	_, err := io.ReadFull(conn, heard)
	return heard, err
}

func read(said dnsmessage.Message, asked string) (answer, bool, error) {
	switch said.RCode {
	case dnsmessage.RCodeSuccess:
	case dnsmessage.RCodeNameError:
		// A CNAME to a name that isn't there is said this way too, so what's in the answer is read first.
		if len(said.Answers) == 0 {
			return answer{}, false, nil
		}
	default:
		return answer{}, false, errors.New("its name server wouldn't say: " + said.RCode.String())
	}
	for _, one := range said.Answers {
		if to, ok := one.Body.(*dnsmessage.CNAMEResource); ok && strings.EqualFold(one.Header.Name.String(), asked) {
			return answer{to: Tidy(to.CNAME.String())}, false, nil
		}
	}
	if len(said.Answers) > 0 {
		return answer{exists: true}, false, nil
	}
	var ask []string
	for _, one := range said.Authorities {
		if server, ok := one.Body.(*dnsmessage.NSResource); ok && !said.Authoritative {
			ask = append(ask, server.NS.String())
		}
	}
	return answer{ask: ask}, false, nil
}
