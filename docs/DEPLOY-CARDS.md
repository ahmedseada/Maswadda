# Cards and pads as apps

## Open as App (works)

Right-click a card or a pad's tab: **Deploy > Open as App**. The command palette has both too. The card or pad gets a window
of its own, with its own taskbar button, name and icon.

- **It is the same card.** A window has its own board (`BoardViewModel`), made by `AppWindowServices`, over the app's one
  database, one undo history, one set of running commands, chats and alerts, and one `AutomationEngine`. A card's window is a
  pad's board that shows one card, so every card type works in it without code of its own.
- **Changes** go through the one history and show in every window at once. What is saved past the history (a chat's answer, an
  alert, a guest) is found by `AppWindowFollower`, which looks whether the database changed. What is typed in one window is
  saved when the user goes on in another.
- **Life.** Closing the full window hides it while app windows are open; closing the last window ends Maswadda. An app window
  whose card or pad is deleted says so and closes; Undo within six seconds brings it back.
- **Starts.** A shortcut holds `--app card:<id>` or `--app pad:<id>` and nothing else. A Maswadda that runs already takes the
  wish over a named pipe that only the same Windows user reaches (`AppWindowPipe`); otherwise Maswadda starts with only that
  window. "Start with Windows" is a shortcut in the Startup folder. Nothing runs because a window opens.
- **Not offered** on a pad that somebody else shares: a guest's window keeps its own limits.

| File in `src/Maswadda.App/AppWindows` | What it does |
|---|---|
| `AppWindowsHost` | opens, places and closes the windows, and tells the rest of the app |
| `AppWindow`, `AppWindowViewModel` | the window, its menu, name, icon and shortcuts |
| `AppWindowServices` | what a window has of its own; everything else is the app's |
| `AppWindowFollower` | brings the boards up to date with the database |
| `AppTarget`, `AppWindowPipe` | what a shortcut can ask for, and handing it over |
| `AppShortcuts`, `TaskbarIdentity`, `AppIcons` | what Windows shows |

## Export as App (a plan, not built)

A folder or program that opens one card or pad on a PC without Maswadda. It joins **Deploy** and the window's menu.

### Measured

Release build for win-x64 on 26 December 2026.

| | Size | Files |
|---|---|---|
| Program that needs .NET on the PC | 89 MB | 128 |
| Program that brings .NET along | 235 MB | 523 |
| Of these, files that only the Idrak parts need | 29 MB | 18 packages |

- **Without the Idrak parts the program does not start**: it shows its "Startup Error" window. `App.xaml.cs` registers them
  directly. An export without AI needs a start that leaves them out, and the AI cards and entries hidden.
- **Models are not in these sizes.** They are Idrak's and stay on the PC they were downloaded to.
- **A PC without .NET** needs the 235 MB version, or the .NET 10 Desktop Runtime. Web pages, Mermaid and the browser in the
  popup also need the WebView2 runtime, which Windows 11 has.
- **Publishing for win-x64 fails today** with NETSDK1152, because `Maswadda.LauncherHost` lands in the output twice. The sizes
  were taken with `-p:ErrorOnDuplicatePublishOutputFiles=false`; the project needs a fix first.

### Which cards can go along

| | Cards |
|---|---|
| Whole | Text, Code, LaTeX, lists, Table, Data viewer, Text diff, Mermaid, Counter, Timer, Calc, Reminder, Calendar, Agenda, Colour palette, Ink, QR code, Contact, Link, and Image, Audio, Video, PDF, File, GIF and stickers with a copy of their file |
| With less | API request without its secret values; Repository for public addresses only; a pad link only when that pad is exported too; Chat with its conversation, and answers only where Idrak and a model are |
| Not | Secret, Account, Mail, Database, MCP tool, Command, Environment, Event, Hook, Clipboard shelf, folder and app shortcuts: they are about this PC, its sign-ins or running programs |

### What must never be exported

- Secrets, tokens, passwords, and the sign-ins of Account, Mail, GitHub, Azure DevOps and MCP servers, also when a card's text or
  a variable holds them.
- Permissions: which commands, tools, hooks and MCP servers were allowed. The other PC asks again.
- Folders of this PC: project folder, linked files (copy the file instead), working folders, shortcuts and their icons.
- Other pads, the undo history, settings, logs, the clipboard shelf, shares and guests.

### Steps

1. Make publishing work, and give the program a start without Idrak.
2. Write the chosen card or pad into a new, empty database, type by type from a list of what is allowed; a type that is not on
   the list does not go. Copying the user's database and deleting from it is not safe: deleted rows can stay in the file.
3. Show the user what goes along and what is left out, before anything is written.
4. Test that no secret, token, permission or path of this PC is anywhere in the exported files.
