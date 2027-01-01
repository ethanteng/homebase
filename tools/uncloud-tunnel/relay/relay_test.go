package relay

import (
	"context"
	"errors"
	"net"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"uncloud.life/uncloud-tunnel/record"
)

func TestAPlainVisitorIsSentToHTTPSOnlyForAHome(t *testing.T) {
	r := &Relay{Zone: "go.uncloud.life"}
	r.routes.get(context.Background(), "cloud.example.com", func(context.Context) (string, error) { return "home.tail9f3a.ts.net", nil })
	r.routes.get(context.Background(), "nobody.example.com", func(context.Context) (string, error) { return "", record.ErrMissing })
	for host, want := range map[string]string{
		"cloud.example.com":     "https://cloud.example.com/s/abc?x=1",
		"Cloud.Example.com.:80": "https://cloud.example.com/s/abc?x=1",
		"nobody.example.com":    "",
		"203.0.113.9":           "",
	} {
		asking := httptest.NewRequest("GET", "http://x/s/abc?x=1", nil)
		asking.Host = host
		said := httptest.NewRecorder()
		r.OnToHTTPS().ServeHTTP(said, asking)
		if got := said.Header().Get("Location"); got != want {
			t.Errorf("%s: sent to %q with %d", host, got, said.Code)
		}
	}
	asking := httptest.NewRequest("GET", "http://go.uncloud.life/", nil)
	said := httptest.NewRecorder()
	if r.OnToHTTPS().ServeHTTP(said, asking); said.Code != http.StatusOK {
		t.Errorf("asked for itself: %d", said.Code)
	}
}

func TestWhereANameLeadsIsRemembered(t *testing.T) {
	now, asked := time.Now(), 0
	var home string
	var problem error
	r := &routes{now: func() time.Time { return now }}
	get := func() (string, error) {
		return r.get(context.Background(), "cloud.example.com", func(context.Context) (string, error) { asked++; return home, problem })
	}

	problem = record.ErrMissing
	if _, err := get(); !errors.Is(err, record.ErrMissing) {
		t.Fatal(err)
	}
	// Somebody adds it, and it works within moments.
	home, problem = "home.tail9f3a.ts.net", nil
	now = now.Add(missingFor)
	if got, err := get(); err != nil || got != home {
		t.Fatalf("%q, %v", got, err)
	}
	if get(); asked != 2 {
		t.Fatalf("asked %d times", asked)
	}
	// Its name server has trouble, which takes nobody's address away.
	problem = errors.New("no answer")
	now = now.Add(time.Hour)
	if got, err := get(); err != nil || got != home {
		t.Fatalf("%q, %v", got, err)
	}
	now = now.Add(keptFor)
	if _, err := get(); err == nil {
		t.Fatal("still going by a record from a day ago")
	}
	// It's taken away, or leads to another home, and that's gone by.
	home, problem = "other.tail9f3a.ts.net", nil
	now = now.Add(missingFor)
	if got, _ := get(); got != home {
		t.Fatalf("%q", got)
	}
	problem = record.ErrMissing
	now = now.Add(knownFor)
	if got, err := get(); err == nil {
		t.Fatalf("still leads to %q", got)
	}
}

func TestManyAtOnceAskOnce(t *testing.T) {
	r, asked, start := &routes{}, make(chan struct{}, 20), make(chan struct{})
	for range 20 {
		go r.get(context.Background(), "cloud.example.com", func(context.Context) (string, error) {
			asked <- struct{}{}
			<-start
			return "home.tail9f3a.ts.net", nil
		})
	}
	<-asked
	time.Sleep(50 * time.Millisecond)
	close(start)
	if home, err := r.get(context.Background(), "cloud.example.com", nil); err != nil || home == "" {
		t.Fatalf("%q, %v", home, err)
	}
	if len(asked) != 0 {
		t.Fatalf("asked %d more times", len(asked))
	}
}

func TestAnOverloadedRelayDoesNotUseAnExpiredRoute(t *testing.T) {
	now := time.Now()
	r := &routes{now: func() time.Time { return now }}
	const name = "cloud.example.com"
	const home = "home.tail9f3a.ts.net"
	r.get(t.Context(), name, func(context.Context) (string, error) { return home, nil })
	r.asking = mostAsking
	now = now.Add(knownFor)
	if got, err := r.get(t.Context(), name, nil); got != home || err != nil {
		t.Fatalf("the previous route should still be available: %q, %v", got, err)
	}
	now = now.Add(keptFor)
	if got, err := r.get(t.Context(), name, nil); got != "" || err == nil {
		t.Fatalf("the expired route was used: %q, %v", got, err)
	}
}

func TestNobodyTakesEverybodysRoom(t *testing.T) {
	var open counted
	first, ok := open.enter("", 3, "from a", 2)
	second, ok2 := open.enter("", 3, "from a", 2)
	if !ok || !ok2 {
		t.Fatal("turned away with room")
	}
	if _, ok := open.enter("", 3, "from a", 2); ok {
		t.Fatal("one visitor had more than their share")
	}
	third, ok := open.enter("", 3, "from b", 2)
	if !ok {
		t.Fatal("somebody else was turned away")
	}
	if _, ok := open.enter("", 3, "from c", 2); ok {
		t.Fatal("more than there's room for")
	}
	first()
	second()
	third()
	if len(open.open) != 0 {
		t.Fatalf("still counted: %v", open.open)
	}
}

func TestSomethingThatIsntABrowserIsLeftAlone(t *testing.T) {
	r := &Relay{Zone: "go.uncloud.life"}
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	go r.Serve(listener)
	conn, err := net.Dial("tcp", listener.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	conn.Write([]byte("GET / HTTP/1.1\r\n\r\n"))
	conn.SetReadDeadline(time.Now().Add(5 * time.Second))
	if n, err := conn.Read(make([]byte, 10)); n != 0 || errors.Is(err, context.DeadlineExceeded) {
		t.Fatalf("said %d bytes back, %v", n, err)
	}
}
