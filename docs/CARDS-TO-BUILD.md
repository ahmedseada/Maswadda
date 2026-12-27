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

## Sandbox

Added 27 December 2026. Not started.

Test a deployed app on IIS or nginx in a computer of its own that is thrown away afterwards.

- **Use:** drop a published folder, choose IIS or nginx, press Start. The card shows the steps, then the address, a status dot and
  the server's log. Buttons: Open, Test again (with a fresh copy), Stop. Load Test can use its address.
- **Isolation:** Windows Sandbox, a part of Windows Pro with its own kernel. Closing it deletes everything inside. No server is
  installed on the PC itself and no setting of it is changed.
- **The app's folder** is shared read-only and copied inside, so the original can't change.
- **Internet and network:** off by default. The sandbox's network also reaches the home or office network, so turning it on asks.
  An app that needs a database outside then can't reach it; a test database goes inside too.
- **Secrets:** warns when the folder holds settings with passwords or keys, before it is shared.
- **A name instead of a number:** each app gets one, such as `myshop.localhost`. Browsers send names that end in `.localhost` to
  this PC by themselves, and the card passes the request on to the sandbox with that name, so rules by host name in IIS and nginx
  are tested too. No DNS server and no administrator rights. Several names can go to one sandbox (`api.` and `www.`).
- **The real name**, such as `shop.example.com`, works in the browser inside the sandbox, whose own hosts file is changed. The hosts
  file of the PC is left alone.
- **HTTPS (SSL):** one switch. The card makes a test certificate for the app's names and sets it up in IIS or nginx. The sandbox
  trusts it, so its browser shows no warning, also for the real name. HTTP can be sent on to HTTPS. The card shows the names and
  the end date. The certificate and its key are deleted with the sandbox.
  - In the browser of the PC a test certificate gives a warning. Maswadda never makes the PC trust one by itself. To check: the
    developer certificate of .NET 10 may already cover names that end in `.dev.localhost`, without a warning.
  - An own certificate (`.pfx`) can be used to test the real one. Its password is typed each time and never saved.
  - To test failures: an expired certificate, or one for the wrong name.
- **Kinds of apps:** ASP.NET Core, Angular and other static sites first; Node and old .NET Framework later.

Limits: Windows allows one sandbox at a time, so one card runs and the others wait. Windows Home does not have it.

To check before building, with a small trial:

- IIS inside the sandbox: can it be switched on without the internet, and how long does it take each time?
- With the network off, can the PC still open the app's address? If not, the browser inside the sandbox shows it, or the network is
  limited to this PC.
- The hosting bundle of .NET and nginx for Windows: downloaded once, by the user's click, from Microsoft and nginx.org.
- nginx for Windows is slower than on Linux: good for testing settings, not for measuring speed. nginx on Linux would need WSL or
  containers, which isolate less or must be installed.
