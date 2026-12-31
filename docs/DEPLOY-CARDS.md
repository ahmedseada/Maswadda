# Cards and pads as apps

## Open as App (works)

Right-click a card or a pad's tab: **App > Open as App**. The command palette has both too. The card or pad gets a window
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
- **Pin on Top** in a card's menu opens the same window over all others; "Always on Top" and "See-through" in the window's menu
  change it, and are remembered for the card. Closing the window leaves the card as it is.
- **Not offered** on a pad that somebody else shares: a guest's window keeps its own limits.

| File in `src/Maswadda.App/AppWindows` | What it does |
|---|---|
| `AppWindowsHost` | opens, places and closes the windows, and tells the rest of the app |
| `AppWindow`, `AppWindowViewModel` | the window, its menu, name, icon and shortcuts |
| `AppWindowServices` | what a window has of its own; everything else is the app's |
| `AppWindowFollower` | brings the boards up to date with the database |
| `AppTarget`, `AppWindowPipe` | what a shortcut can ask for, and handing it over |
| `AppShortcuts`, `TaskbarIdentity`, `AppIcons` | what Windows shows |

## Export as App (works)

**App > Export as App…** on a card and on a pad, in an app window's menu and in the command palette. It makes a folder with a
program that shows only that card or pad, on another Windows PC, without Maswadda. Copy the whole folder and start the program
with a double click.

```
<Name>\
  <Name>.exe      a small start program (Microsoft's own, made at build time)
  Program\        the files of this Maswadda, and exported-app.json, which names the card or pad
  Data\           a new database, the copied pictures and files, the window's name and icon
```

- **Two kinds.** *Small* needs the .NET 10 Desktop Runtime on that PC. *Complete* also has a copy of the .NET that this Maswadda
  runs with, in `Program\dotnet`, and works on any PC with Windows 10 or 11 and the same kind of processor. A Maswadda that was
  published with its own .NET makes only complete apps. The dialog says why when a kind is not possible.
- **Nothing is built.** `ProgramFiles` copies exactly the files that Microsoft's list beside the program
  (`Maswadda.App.deps.json`) names. No SDK and no source are needed.
- **It starts apart.** `ExportedApp` reads `exported-app.json`; then the data folder is `Data` beside `Program`, whatever else is
  installed or set on that PC. Arguments are ignored. There is no full window, no sharing, no join link, no hooks, no MCP
  server, no shortcut and no start with Windows. Timers and reminders do ring. What is changed stays in `Data`.
- **As administrator.** An app with a Deploy card manages IIS, so `exported-app.json` says so and the program starts itself again through
  Windows' question (`AsAdministrator`). After a no it goes on as an ordinary program, and the card shows "Connect". The start program is
  the same for all apps: it is made at build time, and one with an administrator's manifest would leave no way to say no.
- **AI.** Idrak's parts go along, because the program does not start without them. Models never do; the dialog says so.
- **Web pages, Mermaid and the browser in the popup** also need the WebView2 runtime, which Windows 11 has.
- **Writing.** Into a new folder beside the place, which gets its name as the last step. A cancel or a failure removes it. An
  existing name is refused.

### Measured

Release build for win-x64 on 27 December 2026, a Timer card and a pad with four small cards, on a PC with Windows 11.

| | Size | Export | First start | Later starts |
|---|---|---|---|---|
| Small | 81 MB | 0.1 to 0.2 s | 6 to 7 s | 1.5 s |
| Complete | 252 MB | 0.4 s | 7 s | 1.5 s |
| Complete, from a Maswadda published with its own .NET | 212 MB | 0.3 s | 7 s | 1.8 s |

The first start is slow because Windows checks the new files. 29 MB of each are files that only the Idrak parts need.

### Which cards go along

`ExportRules` is the list. A type that is not on it, so also every new one, stays.

| | Cards |
|---|---|
| Whole | Text, Code, LaTeX, lists, Assumptions, Steps, Phases, Panel (a single exported panel brings its cards), Table, Data viewer, Text diff, Mermaid, Explain Error, Counter, Timer, Calc, Reminder, Calendar, Agenda, Colour palette, Ink, QR code, Contact, Link, and Image, Audio, Video, PDF, File, GIF and stickers with a copy of their file |
| With less | Deploy with its published files, without the source folders; API request without secret values, headers with keys, user name and answers; Repository and Project with only their address; a pad link without its pad; Chat as a note with its text |
| Not | Secret, Account, Mail, Database, MCP tool, Command, Environment, Event, Hook, Clipboard shelf, Terminal, Request Chain, SSH, Teams Chat, Test Server, Ruler, Screen to GIF, Agentic Code, TODO finder, Load test, folder and app shortcuts |

A file card stays when its file is missing, looks like keys or passwords, or is a database, a log or a backup. The dialog names
every card that stays or goes with less.

### What is never exported

- `ExportedPad` makes new objects field by field and writes them into a new database, on top of `SharedCards`, which already
  decides what a shared pad shows. The user's database, settings file and folders are never copied.
- `ExportText` replaces keys, passwords, values of secret variables, folders of this PC, and the user's and PC's names in every
  text with `[left out]`. It works with patterns: a secret that looks like an ordinary word is not found, so look at the result.
- Of the variables only those that the cards use go, and a secret one never: its name stays in the text.
- Of the settings only the look goes (theme, text size, grid, code lines, toolbar) and whether AI is on.
- The published files of a Deploy card go as one zip file for each project (`VersionZip`), so nobody copies thousands of small files.
  Nothing in them is changed. The dialog gives their size and the names of settings that look like passwords
  (`PublishedSite.SecretsIn`), never a value: at first those of the files at the top, and after the export those in folders, which are found
  while the files are packed.
- The environment variables that its projects read go along with this PC's values and its name, as suggestions for the server. The dialog
  lists the names. Other variables of this PC never go. The value of a secret goes only when the user ticks "Include these secret
  values", and then in clear; without it only the name goes. They are in `Data\Deploy\<card>\variables.json`.
- Pictures and files go unchanged, also with what they hold inside, such as a photo's place.

`AppExporterTests` plants secrets, names and paths, exports, and searches every byte of the result.
**Known:** Idrak's packages hold the folder they were built in as debug information. Only Idrak's build can leave it out.

### Publishing

`dotnet publish src/Maswadda.App -c Release -r win-x64` works again, also with `--self-contained true`. `Maswadda.LauncherHost` came
in twice (NETSDK1152); it is now built once for every kind of Windows. It always needs .NET on the PC, for running commands.
