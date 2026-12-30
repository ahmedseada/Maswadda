# Plan: nginx as a second target of the Deploy card

**State: only a plan. Nothing is built, and nothing starts without the owner's yes.** Written on 30 December 2026, after the IIS part
([DEPLOY-TO-IIS.md](DEPLOY-TO-IIS.md)) passed its tests on two computers. No AI is in it.

## What you get

The same card and the same steps as with IIS. IIS stays the default.

- When a project is deployed the first time, the card also asks **IIS** or **nginx**. Projects of both can be in one card.
- States, log, versions, rollback, "Deploy all", start, stop and remove look and work as they do now.
- The switch at the top shows **nginx** beside **IIS**: its websites, their paths, and the services of the .NET projects.

## To decide first: where nginx runs

| | Linux server | Windows server |
|---|---|---|
| nginx itself | The normal way to run it | nginx calls it a beta, only one worker does any work, and it is no Windows service [1] |
| .NET projects | A systemd service for each, as Microsoft describes [2] | A Windows service for each. The project needs `AddWindowsService()` in its own code [3], or a small starter of ours |
| How the card reaches it | From your PC over SSH. The exported app does not run on Linux | The exported app on the server, as with IIS |
| What is new to build | The SSH way: copying, commands, rights | Services, and keeping nginx itself running |
| What it adds | Servers that IIS can't be on | Little: IIS already does all of this there |

**Recommendation: Linux first.** Windows only if a server must have nginx.

## How IIS and nginx compare

| In IIS | In nginx |
|---|---|
| Website with port and host name | `server` with `listen` and `server_name`, one file for each website |
| Application under a path, such as `/shop/api` | `location` in that file |
| Application pool | One service for each .NET project. There are no shared pools: projects can share an *account*, not a process |
| Service account of the pool | The user of the service |
| Recycle | Restart of that project's service only |
| Several versions, one live | A folder for each version. The live one is a link that is switched in one step |
| Angular's web.config | `try_files` for deep links, file types, and the `<base href>` as now |
| Log | The service's own log (`journalctl` on Linux [2], a file on Windows), and nginx' error log of that website |

## Rules, the same as with IIS

1. Only files that the card made are changed. One line in nginx' main settings, which includes the card's folder, is added after a yes that
   shows it. Other websites are shown as "other" and only read.
2. Every change is tested by nginx (`nginx -t` [2]) before it is used. If it fails, the old files come back and the user sees nginx' own text.
   A reload lets old workers finish what they are doing, and nginx keeps the old settings when it can't use the new ones [4].
3. A deploy ends only when the new version has shown that it answers. For .NET, the new version starts on a second local port, is asked there,
   and only then nginx sends visitors to it. So nobody waits during an update, and a version that does not start never goes live.
4. .NET projects listen on 127.0.0.1 only. The card picks free ports and remembers them on the server.
5. Passwords, keys and SSH passphrases are never stored, logged or shown. SSH uses the user's own `ssh` program, keys and saved servers,
   as the SSH card does. The card never reads a key.
6. The server has the list of what is installed, so any copy of the card finds the real state again.
7. Nothing is installed by the card. It says what is missing (nginx, .NET) and links to the page.
8. No agent, hook or MCP client can deploy. Nothing waits in the window.

## Steps

| # | Step | Can run beside |
|---|---|---|
| 1 | Contract: a target that is not only IIS. The card talks to one interface, and `IIisManager` becomes one of two. Stored cards stay readable: a card without a target kind means IIS | none, it comes first |
| 2 | nginx settings: write, read, test, take back. Tested with a real nginx and made-up settings | 3, 4 |
| 3 | Services: systemd units for .NET projects, second port, switching, log | 2, 4 |
| 4 | SSH: copy a version, run a fixed list of commands, rights | 2, 3 |
| 5 | Card: the choice in the place window, the nginx view, words that fit both | 2, 3, 4, with a pretend server |
| 6 | Merge, tests, then a real Linux server | after all |

Steps 2 to 5 can go to separate agents at the same time once step 1 is there.

**Used again:** publishing, versions and files, export, states, log view, Deploy all, the rules for paths, and the checks of a published
website (`PublishedSite`). `NginxFiles` of the Test Server card already writes nginx settings for its closed box. `SshClient` finds the SSH
program and the saved servers.

## To find out before building

1. **.NET under a path.** IIS tells the app its path; nginx does not by itself. The app can learn it from `X-Forwarded-Prefix` when it reads
   forwarded headers [5], but many projects don't. To try with a real app: which setting works without changing the project, and what the card
   says when none does.
2. **Real visitor address and https.** The app must trust the headers of the proxy. `ASPNETCORE_FORWARDEDHEADERS_ENABLED` turns this on
   without code, but it trusts every sender [5]. That is only right because rule 4 lets nobody but this computer reach the app.
3. **Rights on Linux.** Changing nginx and services needs root. Either a user with `sudo` that asks for the password in a terminal, or a
   short list of allowed commands that the owner sets up once.
4. **Distributions.** Folders of nginx differ, and SELinux can stop nginx from reaching the app. First Ubuntu and Debian, others later.
5. **.NET on the server.** Published projects need the right .NET runtime there, or have to be published with it for Linux.

## How it is tested

- Settings, services and commands with made-up servers. Nothing in the tests reaches a real server.
- Then on a real Linux server that the owner names: the same list as for IIS (two projects under one path, one that crashes, versions there and
  back, close and open again, restart of the server, remove, and the server as it was before).

## Questions for the owner

1. Linux, Windows, or both? (Recommended: Linux first.)
2. Which Linux, and is there a server or a spare computer to test on?
3. Https with certificates: with this, or later for IIS and nginx together? (Recommended: later, together. The card can't make https addresses in IIS yet either.)

## Sources

1. <https://nginx.org/en/docs/windows.html>
2. <https://learn.microsoft.com/aspnet/core/host-and-deploy/linux-nginx>
3. <https://learn.microsoft.com/aspnet/core/host-and-deploy/windows-service>
4. <https://nginx.org/en/docs/control.html>
5. <https://learn.microsoft.com/aspnet/core/host-and-deploy/proxy-load-balancer>
