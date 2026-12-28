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

## Phases

Agreed on 28 December 2026. Built.

The big stages of a project in a row, with the current one marked: Plan, Design, Build, Test, Launch.

- **A phase:** a name, its own short task list, and a first and last day if wanted.
- **Progress:** "3 of 5" and a small bar for each phase, and one bar for all of them.
- **Moving on:** when all tasks of the current phase are done, the card offers "Next phase". It never moves by itself.
- **Late:** a phase after its last day with work left turns amber and says "late".
- **Views:** a row, or a list on a narrow card. The right-click menu has the choice.
- **Hooks:** "a phase is started" and "a phase is finished" in "When…" and on Event cards.
- **Tasks:** they are in the task panel and its counts, and can be ticked there.
- **Not yet:** the days of a phase in the calendar and agenda, and sending one phase to an agent. The whole card can be sent.

## Panel

Agreed on 28 December 2026. Not built yet.

A titled box that really holds other cards.

- **In and out:** drag a card in or out.
- **Together:** the panel moves, folds and arranges its cards.
- **Layout:** free, columns or a grid.
- **Delete:** deleting the panel leaves its cards on the pad.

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


## Test Server

Built with nginx. IIS is left out: IIS Express does not start in the closed box (Windows refuses it http.sys), and without the box the
owner wants no server.
