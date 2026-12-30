# Uncloud's new-mail notification relay

This is for whoever publishes Uncloud. Nobody running Uncloud needs to read it. What notifications do,
and what counts as new mail, is in [`mail.md`](mail.md#notifications).

## The problem it solves

Apple only takes a notification for an app from whoever holds that app's push key. Every Uncloud is
a different computer in a different house, and none of them can be given the key: anybody with it
could send anything to every phone with the app. So the key is held once, centrally, and each host
asks there.

## What passes through, and why that's acceptable

`api/mail-push.js`, at `POST https://www.uncloud.life/api/mail-push`, takes two things:
- a phone's push address, which Apple made for the app on that phone
- whether that phone runs a build from Xcode, which Apple's sandbox reaches

It tells Apple to show **New mail** on that phone, **New message** when the host says `kind: "chat"`
([`chat.md`](chat.md#notifications)), **New booking** for `kind: "booking"`
([`calendar.md`](calendar.md#the-iphone-app)), or **Somebody is at your room** for `kind: "call"`
([`calls.md`](calls.md#the-iphone-app)). For `kind: "reminders"` it shows nothing, and has Apple wake the app to
look again at what it's to remind somebody of ([`calendar.md`](calendar.md#waking-the-iphone)). And nothing else:
- Every notification is one of those five. Nothing else from the request ends up in it. A host from
  before Chat sends no kind, and one the relay doesn't know is mail. So the relay has to know a kind before any host
  sends it: an older one would show *New mail* each time a phone was to be woken.
- No sender, subject, count or account ever reaches the relay, Vercel or Apple. The number on the app's icon is asked of
  the host by the phone itself ([`ios.md`](ios.md#the-number-on-the-icon)), which `mutable-content` lets it do.
- They learn that some phone had new mail, a new message, a new booking or somebody at its room, or was to look again at its
  reminders, at some time.

A push address is known only to the phone and its own host. Apple makes it, it's too long to guess,
and it's no good for any other app. Somebody who did get hold of one could send that one phone "New
mail", and nothing else. That's the whole of the risk, so the relay has no other check, holds no state
and keeps nothing.

Apple's answer is passed back. A phone Apple says is gone (the app deleted, or its notifications
reset) is answered 410, and the host forgets it.

## Setting it up

1. **Turn on push for the app.** In the Apple Developer account that signs the app
   ([developer.apple.com/account](https://developer.apple.com/account)), under **Certificates,
   Identifiers & Profiles**, then **Identifiers**, open `life.uncloud.ios` and tick **Push
   Notifications**. Nothing under it needs configuring: the key below does instead of certificates.
2. **Make a push key.** Under **Keys**, add a key with **Apple Push Notifications service (APNs)**
   ticked, for both the sandbox and production. Download the `.p8` file: Apple offers it once. Note
   the key's **Key ID**, and the **Team ID** at the top right of the account.
3. **Put it in the project's settings.** In the Vercel project that serves uncloud.life, under
   **Settings**, then **Environment Variables**, for Production:
   - `APNS_KEY`: the `.p8` file's text, as it is. Its line breaks may be written as `\n`, or the whole
     file given in base64, whichever pastes more easily.
   - `APNS_KEY_ID`: the Key ID.
   - `APNS_TEAM_ID`: the Team ID.

   Then deploy again, so the function reads them.
4. **Check it.** Until all three are set, the relay answers 503 and hosts say so in their logs.
5. **Let TestFlight builds carry push.** Set the repository variable `IOS_PUSH` to `true`
   ([`ios.md`](ios.md#turning-on-testflight)), and run CI by hand on a branch once to see the signed
   app say `aps-environment` `production`. Builds before then work, but are never given a push
   address.

`APNS_TOPIC` changes the app it sends for from `life.uncloud.ios`. A host's
`Homebase:Mail:PushRelay` changes where it asks. Both are for somebody running their own build of the
app against their own key and relay.

## What to know once it's running

- **Vercel's request logs hold push addresses**, with the time and the asking host's address. Worth
  knowing rather than worth fixing: see above for what one is good for.
- **Anybody can ask the relay**, with made-up push addresses: Apple turns those down, but every one
  counts against what Apple allows the key. A secret shared with hosts wouldn't stop it, since every
  host's source is public. If it's ever seen, rate-limit `/api/mail-push` by address in the Vercel
  project's firewall: a host asks at most once every 30 seconds for each person.
- **Losing the key** stops notifications and nothing else. Revoke it at Apple, make another, and set
  it again. Phones are reached at the same addresses.
- **An outage of the relay** loses the notifications sent during it. Mail itself isn't touched, and the
  app catches up when it's opened. Hosts don't try again: the next mail sends another.
- **Apple limits how often one phone may be told.** Hosts tell each phone at most once every 30
  seconds, and Apple collapses notifications the phone hasn't looked at into one.
