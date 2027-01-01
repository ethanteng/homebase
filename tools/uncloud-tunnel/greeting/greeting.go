// Package greeting is what Uncloud's relay says to a home before a visitor's own bytes start: which name they asked
// for, and where they really are. It travels inside the relay's TLS connection to the home's ts.net address, so nobody
// between the two reads it.
//
// The home's ts.net address is open to everybody, so the relay signs each greeting, or anybody could claim to be any
// visitor and dodge the sign-in throttle. It signs rather than sending a shared word because every home hears it: one
// home could say a word it had heard to another. A greeting names the home it's for, so one home's is no use at another.
package greeting

import (
	"crypto/ed25519"
	"encoding/binary"
	"encoding/json"
	"errors"
	"io"
	"net/netip"
)

// Greeting opens a connection from the relay.
type Greeting struct {
	// Home is the ts.net name this was said to.
	Home string `json:"home"`
	// Name is the address the visitor asked for.
	Name string `json:"name"`
	// Visitor is where they are.
	Visitor netip.Addr `json:"visitor"`
}

const most = 2048

// context keeps a signature made here from standing for anything else the key might ever sign.
const context = "uncloud relay greeting 1\n"

// Write says g, signed with key.
func Write(w io.Writer, key ed25519.PrivateKey, g Greeting) error {
	body, err := json.Marshal(g)
	if err != nil {
		return err
	}
	if len(body) > most {
		return errors.New("the greeting is too long")
	}
	// All together, so it goes in one record.
	said := binary.BigEndian.AppendUint16(nil, uint16(len(body)))
	said = append(said, body...)
	said = append(said, ed25519.Sign(key, append([]byte(context), body...))...)
	_, err = w.Write(said)
	return err
}

// Read takes exactly the greeting off r, leaving the visitor's bytes behind it untouched. Only one signed by one of
// keys and said to home is a greeting.
func Read(r io.Reader, keys []ed25519.PublicKey, home string) (Greeting, error) {
	var size [2]byte
	if _, err := io.ReadFull(r, size[:]); err != nil {
		return Greeting{}, err
	}
	length := int(binary.BigEndian.Uint16(size[:]))
	if length > most {
		return Greeting{}, errors.New("not a greeting")
	}
	rest := make([]byte, length+ed25519.SignatureSize)
	if _, err := io.ReadFull(r, rest); err != nil {
		return Greeting{}, err
	}
	body, signature := rest[:length], rest[length:]
	signed := false
	for _, key := range keys {
		signed = signed || ed25519.Verify(key, append([]byte(context), body...), signature)
	}
	if !signed {
		return Greeting{}, errors.New("not from the relay")
	}
	var g Greeting
	if err := json.Unmarshal(body, &g); err != nil {
		return Greeting{}, errors.New("not a greeting")
	}
	if g.Home != home || !g.Visitor.IsValid() {
		return Greeting{}, errors.New("a greeting for somebody else")
	}
	return g, nil
}
