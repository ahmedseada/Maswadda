# Cards to build

Cards without AI that the owner wants. On 27 December 2026 the owner agreed that all cards below are built; a card added later waits
for a new yes. Cards with AI are in
[MASWADDA-AI-FEATURES.md](MASWADDA-AI-FEATURES.md).

## Teams Chat

Added 27 December 2026.

One Microsoft Teams chat in a card: pick a chat, read it and go on chatting. A second card holds a second chat.

- **Pick:** click the name at the top and search the one-to-one, group and meeting chats.
- **Chat:** the latest messages, older ones on scrolling up, a box to reply; Enter sends as the signed-in user.
- **Remembers:** the card saves which chat it shows, never the messages.
- **New messages:** read when the pad opens, when the user comes back to the window or clicks into the message box, after sending,
  and with the Refresh button. Not every few seconds, as first planned: Microsoft allows an app to look for changes in Teams by
  itself [only once a day](https://learn.microsoft.com/en-us/graph/api/resources/teams-api-overview#polling-requirements) and may
  block one that does more. Live messages need a server that Microsoft can reach.
- **Private:** messages stay out of search, AI, shared pads and exports.
- **First version:** text, links and emoji. Pictures and files are links that open Teams. No calls and no new chats.

Needs:

- A work or school account. Microsoft does not offer these chat calls to personal accounts.
- The Microsoft client ID of [SIGN-IN-REGISTRATION.md](SIGN-IN-REGISTRATION.md), with the Microsoft Graph delegated permissions
  `Chat.Read`, `ChatMessage.Send` and `User.Read`.
- No payment: Microsoft has [not charged for the Teams calls](https://learn.microsoft.com/en-us/graph/metered-api-list) since
  25 August 2025.
- No administrator by Microsoft's own rules for these permissions, but an organization can ask for its approval or block the
  sign-in by code.
- [Limits](https://learn.microsoft.com/en-us/graph/throttling-limits): one request a second for a chat, one message a second from a user.

Tests use a pretend server only, never Microsoft's.

## SSH

Added 27 December 2026.

One server in a card: click Connect and use it in a real terminal.

- **Look:** the server's name, a status dot and one button. When connected, the terminal fills the card.
- **Add:** type `user@host`, paste an `ssh` command, or choose a server from the user's own SSH settings.
- **Menu:** copy the ssh command, a command to run after connecting, one port forward, keep alive, reconnect.
- **Reuses:** the terminal of the Terminal card and the SSH program that comes with Windows. No new library.
- **Passwords:** never asked for or saved by Maswadda; they are typed in the terminal, where ssh asks.
- **Safety:** connects only on a click, never by itself. The check of a server's identity always stays on. A command to run after
  connecting must be allowed first.
- **Private:** what the terminal shows stays out of search, AI, shared pads and exports.

Needs: nothing to register. A real server to try it with at the end; tests use a pretend one.

## Load Test

Added 27 December 2026.

One card that measures a web address or a command, with a switch for three ways:

- **Load:** a fixed number of requests, some at the same time. Shows how many failed, the typical and the slowest time.
- **Stress:** more and more at the same time until it slows down or fails. Shows where that happens.
- **Benchmark:** runs the same thing several times and compares it with the last saved run, or two things with each other.

It starts only on a click, always has a limit and a Stop button, and first allows only addresses on this computer. Any other
address asks each time, because such a test can take a server down. It can use the request of an API Request card.

## TODO Finder

Added 27 December 2026.

Every `TODO`, `FIXME` and `HACK` of a folder with its file and line, in groups by file. A click opens the line; one can become a
task. It leaves out `bin`, `obj`, `node_modules` and what `.gitignore` names, reads in the background, and changes no file.

## Pin

Added 27 December 2026.

Keeps a picture, text or card on top of all windows in a small window. Size and see-through can be set; closing it leaves the card
as it is. Run as app may already do most of this: check it first.

## Ruler

Added 27 December 2026.

Measures on the screen in pixels: drag from one point to another and see width, height and distance. Escape ends it. The result can
be copied or put on the pad. Must be right on screens with another scaling and on several screens.

## Screen to GIF

Added 27 December 2026.

Mark an area, record it, stop, and the GIF is on the pad. A red frame shows what is recorded; no sound, nothing is recorded before
the click, and there is a limit on length and size. To check before building: how to write the GIF without a new library.

## Test Server

Added 27 December 2026. The owner wants a minimal environment, not Windows Sandbox.

Test a deployed app on IIS or nginx inside the card: no desktop, no extra window, thrown away on Stop.

- **Use:** drop a published folder, choose IIS or nginx, press Start. The card shows a name, a status dot and one button; the
  server's log opens on a click. "Test again" starts with a fresh copy. Load Test can use the address.
- **Windows first:** the owner's real server is Windows. Both servers run on this Windows, without a virtual machine: IIS Express,
  which reads the same `web.config` as IIS, and nginx for Windows.
- **Isolation:** each run starts in a Windows AppContainer, the closed box that Store apps run in. Inside it the server and the app
  see only their own copy: not the user's files, no internet, no other computer. A job object limits memory and ends every process
  on Stop. The card offers this only if the trial shows that it works; it never says "isolated" when it is not.
- **No second way:** the owner decided on 27 December 2026 that a server which does not run in that box is left out. If neither
  does, the card is not built.
- **Linux, later and optional:** nginx on a throwaway CentOS Stream or Alpine in WSL, for people whose server is Linux.
- **Always:** the app runs from a copy, with its own temporary folder, settings and port, only reachable from this PC, with a limit
  on memory; everything it started ends with it. Several cards can run side by side.
- **Not a virtual machine:** the app shares the Windows kernel, so this is for one's own apps, not for harmful ones.
- **Name:** `myshop.localhost` in the browser of the PC, passed on with that name, so rules by host name are tested. No DNS server
  and no administrator rights. The PC's hosts file is left alone, so a real name such as `shop.example.com` is sent by the card's own
  test request, not typed in the browser.
- **HTTPS (SSL):** one switch, with a test certificate for these names, deleted on Stop. HTTP can be sent on to HTTPS. The browser
  warns about a test certificate; Maswadda never makes the PC trust one by itself. An own `.pfx` can be used; its password is typed
  each time and never saved. An expired certificate or one for the wrong name can be tried on purpose.
- **Secrets:** warns when the folder holds settings with passwords or keys. An app that finds its real database there would use it.

**Trial, 27 December 2026** (Windows 11 Pro 26300, .NET 10.0.16, no administrator):

- **nginx 1.30.9 works in the box**, also with HTTPS from a certificate file, several names, and an ASP.NET Core app behind it. The
  user's files, other drives, the internet, the local network and other programs of this PC were closed. Stop took under half a
  second and left nothing. The PC reaches it through a named pipe and a small forwarder in the box, because Windows closes loopback.
- **IIS Express does not start in the box:** Windows refuses it the part of the system it listens with (http.sys). By the owner's
  rule it is left out, so this card can't test `web.config` or the ASP.NET Core module.
- An app in the box can't reach a database or an online service, not even a SQL Server on the same PC.
- The developer certificate of .NET 10 covers names that end in `.dev.localhost`.
- The card needs `userenv.dll` and `advapi32.dll`, which the rule test does not allow yet: this needs the owner's yes.

## Request Chain

Added and agreed on 27 December 2026. Built after SSH and Teams Chat.

Several requests in a row that do one task together, such as sign in, create an order, pay it and check it.

- **Look:** one line per step with its number, method, name and a mark: waiting, running, done with its time, failed. One button: Run.
- **Steps** are the API Request cards of the pad, dragged in, or requests written in the chain itself. They can be moved, copied and
  switched off.
- **Passing on:** a step keeps a part of its answer under a name (`token` from `data.accessToken`, a header or the status); the next
  ones use it as `{{token}}`. A click on a value in the answer does it, without writing a path.
- **Checks:** the status, a value in the answer, the time. The chain stops at the first failure and shows what was sent and what came
  back; a step can be told to go on, or to wait and ask again until a value is there, with a limit.
- **Runs:** all, from one step on, or only one. Values can come from the pad's variables or a small table, one run for each row.
- **Safety:** starts on a click. The first run shows every address; a step that changes something at an address outside this PC
  is allowed once for the card, and again when it was changed. Tokens are kept in memory only and shown masked. No scripts.
- **With others:** Load Test can run a whole chain, a Hook card can start an allowed one.

No AI.
