using System.Net;
using System.Text.Json;

namespace CalendarSpike;

// Stand-ins for Uncloud's own screens, with as little on them as Uncloud's would have, so what they
// feel like is what the spike finds out.
static class Page
{
    public static string Connect(string kind) => ConnectHtml.Replace("__KIND__", JsonSerializer.Serialize(kind), StringComparison.Ordinal);

    // Where a sign-in ends when this computer, or catch on another, caught it: the tab Google left.
    public static string Done(FinishStatus? status)
    {
        var connected = status?.Stage == "connected";
        var message = connected
            ? "Connected to Google. You can close this tab."
            : status?.Problem ?? "Something went wrong.";
        return $$"""
            <!doctype html>
            <html lang="en">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{(connected ? "Connected" : "Not connected")}}</title>
            <style>{{Styles}}</style></head>
            <body><main><h1>{{(connected ? "Connected" : "Not connected")}}</h1><p>{{WebUtility.HtmlEncode(message)}}</p></main></body>
            </html>
            """;
    }

    const string Styles = """
        :root { color-scheme: light dark; }
        body { font: 16px/1.45 -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; margin: 0; padding: 32px 16px;
               background: Canvas; color: CanvasText; }
        main { max-width: 520px; margin: 0 auto; }
        h1 { font-size: 22px; margin: 0 0 20px; }
        .button { display: inline-block; background: #0a66d8; color: #fff; border: 0; border-radius: 8px; padding: 10px 18px;
                  font: inherit; text-decoration: none; cursor: pointer; }
        .button[aria-disabled="true"] { opacity: .5; pointer-events: none; }
        input { width: 100%; box-sizing: border-box; font: inherit; padding: 10px; border: 1px solid #8e8e93;
                border-radius: 8px; margin: 0 0 12px; background: Field; color: FieldText; }
        .problem { color: #d70015; }
        .quiet { opacity: .65; font-size: 14px; }
        li { margin: 4px 0; }
        [hidden] { display: none !important; }
        """;

    const string ConnectHtml = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Connect Google</title>
        <style>
        """ + Styles + """
        </style>
        </head>
        <body>
        <main>
          <h1>Connect Google</h1>

          <section id="start">
            <a id="connect" class="button" target="_blank" rel="noopener" aria-disabled="true">Connect Google</a>
          </section>

          <section id="paste" hidden>
            <p>When Google ends on a page that won't open, copy its address and paste it here.</p>
            <form id="form">
              <input id="address" autocomplete="off" autocapitalize="off" autocorrect="off" spellcheck="false"
                     placeholder="http://127.0.0.1:…" aria-label="Address">
              <button class="button" type="submit">Finish</button>
            </form>
            <p id="problem" class="problem" hidden></p>
          </section>

          <section id="done" hidden>
            <p id="summary"></p>
            <ul id="lines"></ul>
            <a class="button" href="/">Again</a>
          </section>

          <p id="kind" class="quiet" hidden>As the iPhone app would: Google returns to an address only an app opens.</p>
        </main>
        <script>
        const kind = __KIND__;
        const $ = (id) => document.getElementById(id);
        let state = null;
        let polling = false;

        // The sign-in is begun as the page opens, so Connect is a plain link: a window opened after
        // waiting on the host would be stopped as a pop-up.
        async function begin() {
          const response = await fetch("/start", { method: "POST" });
          const body = await response.json();
          state = body.state;
          $("connect").href = body.authorizeUrl;
          $("connect").setAttribute("aria-disabled", "false");
        }

        $("connect").addEventListener("click", () => {
          // Kept alive, since the click is also opening Google in another tab.
          fetch(`/clicked?state=${encodeURIComponent(state)}`, { method: "POST", keepalive: true });
          $("paste").hidden = false;
          poll();
        });

        $("form").addEventListener("submit", async (event) => {
          event.preventDefault();
          $("problem").hidden = true;
          const response = await fetch("/finish", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ address: $("address").value, state, via: "pasted" }),
          });
          show(await response.json());
        });

        // A sign-in caught by this computer or by the app ends somewhere else, so keep asking.
        async function poll() {
          if (polling) return;
          polling = true;
          while (state) {
            await new Promise((resolve) => setTimeout(resolve, 1500));
            if (!state) break;
            const response = await fetch(`/status?state=${encodeURIComponent(state)}`);
            const status = await response.json();
            if (status.stage === "connected" || status.stage === "failed") show(status);
          }
        }

        function show(status) {
          if (status.stage === "waiting" || status.stage === "finishing") {
            $("problem").textContent = status.problem ?? "";
            $("problem").hidden = !status.problem;
            return;
          }
          if (status.stage === "unknown") {
            $("problem").textContent = status.problem;
            $("problem").hidden = false;
            return;
          }
          state = null;
          $("start").hidden = true;
          $("paste").hidden = true;
          $("done").hidden = false;
          $("summary").textContent = status.stage === "connected"
            ? `Connected, by ${status.way}, ${status.seconds} s after ${status.since}.`
            : status.problem;
          $("lines").replaceChildren(...status.lines.map((line) => {
            const item = document.createElement("li");
            item.textContent = line;
            return item;
          }));
        }

        $("kind").hidden = kind !== "ios";
        begin();
        </script>
        </body>
        </html>
        """;
}
