# Calendar spike

Before Uncloud connects Google Calendar, this finds out how somebody does it from their own laptop or
phone, when Uncloud runs on another computer, usually a Mac mini nobody sits at. Google returns a
sign-in only to `127.0.0.1` on the computer the browser is on, which there isn't Uncloud, so this is
the part that decides whether people manage to connect Google at all.

Nothing here is part of Uncloud. It uses only .NET and Kestrel, which Uncloud already has. What the
runs find goes into the design, [`docs/calendar.md`](../../docs/calendar.md#from-another-computer),
which says why the obvious ways (returning to the host's own address, a relay at uncloud.life,
Google's old copy-the-code page) can't be used.

## The ways it tries

| Way | Run | What happens |
| --- | --- | --- |
| On the host itself | `serve`, and open its page on the same computer | Google returns to `127.0.0.1`, which is the host, and it finishes on its own. The control: this is how it would always work if people sat at the host. |
| Paste the address | `serve`, and open its page on another computer or a phone; or `serve --no-catch` and open it on the same computer | Google returns to `127.0.0.1` on that computer, where nothing answers. The person copies the address of the page that didn't open and pastes it into Uncloud's page. |
| The Uncloud app catches it | `catch` on the other computer, then open `serve`'s page there | The app, listening on `127.0.0.1`, takes the sign-in and hands it to the host. Nothing to copy. Only for computers with the app. |
| The iPhone app's kind | `serve --client ios` | Google returns to an address only the iPhone app opens. A browser can't, so this pastes the address from Chrome's console, where Chrome says it couldn't open it. What it tests is whether the host can finish a sign-in begun as the iPhone app. |
| Sign-in for devices | `device` | Whether Google allows calendars there at all. Expected not. |

Every sign-in that finishes is then used as Uncloud would use it: which scopes Google granted (its
page lets people untick them), whether a refresh token came back and works, how many calendars and
events there are and how long copying them all took, what changed since (with each calendar's sync
token), and Google's free/busy for the next week. Then it's revoked. Calendar names are left out unless
`--show`, so the output is safe to paste. Nothing is written to disk.

## Setting up Google's apps, once

In the [Google Cloud console](https://console.cloud.google.com/), with the Google account you'll try it
with or any other:

1. **Make a project**, such as *Uncloud calendar spike*.
2. **APIs and services → Library**: find **Google Calendar API** and enable it.
3. **Google Auth Platform → Branding**: an app name and a support email. **Audience**: *External*,
   left in *Testing*, and add the Google accounts you'll sign in with as test users. **Data access**:
   add `calendar.readonly` and `calendar.events`.
4. **Clients → Create client → Desktop app.** Its client ID and secret are `GOOGLE_CLIENT_ID` and
   `GOOGLE_CLIENT_SECRET`.
5. For the iPhone app's kind: **Create client → iOS**, with any bundle ID, such as
   `life.uncloud.calendar-spike`. Its client ID is `GOOGLE_IOS_CLIENT_ID`. It has no secret.
6. For `device`: **Create client → TVs and Limited Input devices.** Its ID and secret are
   `GOOGLE_DEVICE_CLIENT_ID` and `GOOGLE_DEVICE_CLIENT_SECRET`.

An app left in *Testing* only lets its test users in, and their sign-ins stop after 7 days, which is
fine here. Delete the project when you're done.

## Running it

It needs the .NET SDK, which `scripts/dotnet.sh` finds as it does for Uncloud. Put the apps in the
environment first:

```sh
export GOOGLE_CLIENT_ID=… GOOGLE_CLIENT_SECRET=…
./scripts/dotnet.sh run --project tools/calendar-spike -- serve
```

`serve` prints an address for every network the computer is on. macOS asks whether `calendar-spike`
may accept incoming connections: allow it, so the other computer or the phone can open the page.

- **Pasting, from a phone**: on the same Wi-Fi, open the printed address, **Connect Google**, sign in,
  and when Google ends on a page that won't open, copy that page's address, go back to the first tab
  and paste it.
- **Pasting, from another computer**: the same, from its browsers.
- **Pasting, from this computer's own browsers**: `serve --no-catch`, then open
  `http://localhost:8790` in Safari, Chrome and Firefox here. With nothing catching the sign-in, each
  ends on the same page that won't open as on any other computer.
- **The app catching it**, on the other computer, which needs this repository and .NET there:

  ```sh
  ./scripts/dotnet.sh run --project tools/calendar-spike -- catch --host http://<serve's address>
  ```

  then open `serve`'s page in a browser on that computer. To try it on one computer, start `catch`
  first and `serve` second: `serve` finds the port taken and leaves catching to `catch`. The browser's
  side of it is the same.
- **The iPhone app's kind**: `GOOGLE_IOS_CLIENT_ID=… … -- serve --client ios`, then open the page in
  Chrome on the Mac and click **Connect Google**. On Google's tab, before going through its pages,
  open the console (**View → Developer → JavaScript Console**). At the end Google sends the browser to
  the iPhone app's own address, which nothing on the Mac opens, and Chrome says so in the console:
  *Failed to launch 'com.googleusercontent.apps…' because the scheme does not have a registered
  handler.* Copy the address between the quotes and paste it into the spike's page. A person would
  never do this; the iPhone app would take the address itself. What matters is whether the host can
  finish the sign-in with it, and stay signed in.
- **Devices**: `GOOGLE_DEVICE_CLIENT_ID=… GOOGLE_DEVICE_CLIENT_SECRET=… … -- device`.

| Option | |
| --- | --- |
| `--listen <host:port>` | Where `serve`'s page is: `0.0.0.0:8790`, every network, unless told otherwise. `127.0.0.1:8790` keeps it to this computer. |
| `--port <n>` | The `127.0.0.1` port Google returns a desktop app's sign-in to: `53682`. `serve` and `catch` have to agree. |
| `--minutes <n>` | How long `serve` or `catch` keeps going: 30. |
| `--show` | Also print calendar names. |
| `--keep` | Don't revoke each sign-in at the end. Revoke it yourself at myaccount.google.com/connections. |
| `--no-catch` | `serve` doesn't catch sign-ins that end on its own computer, so that computer's browsers can try pasting. |

While `serve` runs, anybody on the network can open its page. That gets them nothing without signing
in to Google themselves: a sign-in is found only by its random state, its verifier never leaves the
process, and nothing it reads is kept.

## What to note

For each browser tried (Safari, Chrome and Firefox on a Mac, Edge on Windows, Safari and Chrome on an
iPhone) and each way:

- **Did it connect**, and how many seconds from **Connect** to connected (the page says).
- **The page that didn't open**: what it says, and whether its address is in sight. Safari shows only
  `127.0.0.1` until the address bar is tapped.
- **Copying it**: how many taps or clicks, and whether what was copied was the whole address. A paste
  missing its state still works, and the page says so.
- **Finding the way back** to Uncloud's tab, on a phone above all.
- **Google's pages**: the warning that the app isn't verified, and whether calendars were ticked
  already on the page that asks for them, or had to be ticked.
- **Anything Google said** in place of connecting.
