# Cards to build

Cards without AI that the owner wants. Nothing here starts before the owner says so. Cards with AI are in
[MASWADDA-AI-FEATURES.md](MASWADDA-AI-FEATURES.md).

## Teams Chat

Added 27 December 2026. Not started.

One Microsoft Teams chat in a card: pick a chat, read it and go on chatting. A second card holds a second chat.

- **Pick:** click the name at the top and search the one-to-one, group and meeting chats.
- **Chat:** the latest messages, older ones on scrolling up, a box to reply; Enter sends as the signed-in user.
- **Remembers:** the card saves which chat it shows, never the messages.
- **New messages:** it asks Microsoft every few seconds while the card is visible, less often when not.
- **Private:** messages stay out of search, AI, shared pads and exports.
- **First version:** text, links and emoji. Pictures and files are links that open Teams. No calls and no new chats.

Needs:

- A work or school account. Microsoft does not offer these chat calls to personal accounts.
- The Microsoft client ID of [SIGN-IN-REGISTRATION.md](SIGN-IN-REGISTRATION.md), with the Microsoft Graph delegated permissions
  `Chat.Read`, `ChatMessage.Send` and `User.Read`.
- To check before building: whether Microsoft charges for these calls, their limits, and whether an administrator must agree.

Tests use a pretend server only, never Microsoft's.

## SSH

Added 27 December 2026. Not started.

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

Added 27 December 2026. Not started.

One card that measures a web address or a command, with a switch for three ways:

- **Load:** a fixed number of requests, some at the same time. Shows how many failed, the typical and the slowest time.
- **Stress:** more and more at the same time until it slows down or fails. Shows where that happens.
- **Benchmark:** runs the same thing several times and compares it with the last saved run, or two things with each other.

It starts only on a click, always has a limit and a Stop button, and first allows only addresses on this computer. Any other
address asks each time, because such a test can take a server down. It can use the request of an API Request card.

## TODO Finder

Added 27 December 2026. Not started.

Every `TODO`, `FIXME` and `HACK` of a folder with its file and line, in groups by file. A click opens the line; one can become a
task. It leaves out `bin`, `obj`, `node_modules` and what `.gitignore` names, reads in the background, and changes no file.

## Pin

Added 27 December 2026. Not started.

Keeps a picture, text or card on top of all windows in a small window. Size and see-through can be set; closing it leaves the card
as it is. Run as app may already do most of this: check it first.

## Ruler

Added 27 December 2026. Not started.

Measures on the screen in pixels: drag from one point to another and see width, height and distance. Escape ends it. The result can
be copied or put on the pad. Must be right on screens with another scaling and on several screens.

## Screen to GIF

Added 27 December 2026. Not started.

Mark an area, record it, stop, and the GIF is on the pad. A red frame shows what is recorded; no sound, nothing is recorded before
the click, and there is a limit on length and size. To check before building: how to write the GIF without a new library.

## Test Server

Added 27 December 2026. Not started. The owner wants a minimal environment, not Windows Sandbox.

Test a deployed app on IIS or nginx inside the card: no desktop, no extra window, thrown away on Stop.

- **Use:** drop a published folder, choose IIS or nginx, press Start. The card shows a name, a status dot and one button; the
  server's log opens on a click. "Test again" starts with a fresh copy. Load Test can use the address.
- **Windows first:** the owner's real server is Windows. Both servers run on this Windows, without a virtual machine: IIS Express,
  which reads the same `web.config` as IIS, and nginx for Windows.
- **Isolation:** each run starts in a Windows AppContainer, the closed box that Store apps run in. Inside it the server and the app
  see only their own copy: not the user's files, no internet, no other computer. A job object limits memory and ends every process
  on Stop. The card offers this only if the trial shows that it works; it never says "isolated" when it is not.
- **Second way,** if IIS Express does not run in that box: a Windows user of its own with few rights. It needs the administrator
  once, and such a user can often still read other drives, so it is weaker.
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

To check before building, with a small trial: do IIS Express, its ASP.NET Core module and nginx start in an AppContainer; can the PC
open their address, because Windows closes such boxes also for connections from the same PC; are the user's files and the internet
really closed; starting time and memory; HTTPS; whether the developer certificate of .NET 10 covers names that end in
`.dev.localhost`.
