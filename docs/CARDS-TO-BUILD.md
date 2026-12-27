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
