# Deploy apps to IIS

The **Deploy** card shows each of your apps as a line of three stops: **Source**, **Published** and **Live**. The way from one stop to the next is
the button: **Publish** builds a new version, **Deploy** puts it on IIS. Export the card, copy it to a server, and it does the same there. An exported
card has no sources, so its lines begin at Published.

## How to read it

| You see | It means |
|---|---|
| A way with a strong colour | Something waits: files changed since the last publish, or a published version that is not live yet |
| A quiet way | Nothing waits. You can still click it to publish or deploy again |
| Something moving on a way | It goes on now, with its step and its time. **Cancel** stops it |
| Red, with a reason | It stopped there. What can help stands beside the reason, and the log is one click away |
| One line with a green dot | It runs and nothing waits. Click beside its name to open it |

Apps that need something stand first and open by themselves. An app never moves while the mouse or the keyboard is on it.
"3 changes" counts the source files that are newer than the last publish; point at it for since when and the first names. When the card doesn't know, it says nothing.

Click a stop to see and change what belongs to it:

| Stop | What is there |
|---|---|
| Source | The environment to build with, and the folder that it is built from |
| Published | The version and its size, the publish folder, and **Clear Published** |
| Live | The website and path, the application pool, the account, the variables, the backup, and the folder that IIS runs |

## On your PC

1. Add a Deploy card and drop project folders or project files on it, paste them, or choose **+** at its top. You can also take the
   projects of an Environment card. The card finds out what each one is; a folder that is published already is taken as it is.
   They are on the card at once. Adding builds nothing.
2. Choose **Update** at the top. It lists what waits, with a tick for the publish and one for the deploy of each app, and why. Take out what you
   don't want, or show the rest to do it once more. Nothing starts before you choose the button under the list. Apps are built and deployed at the
   same time where that is safe ([what goes together](#what-is-published-at-the-same-time)). A deploy starts as soon as its own publish is done, and
   an app that fails doesn't stop the others.

   For one app, choose **Publish** or **Deploy** on its line. While it builds, a click on **Deploy** lets the deploy follow; another click takes that back.
   One that has to wait says **Publish next**, and for what. **Cancel** takes it out.
   **Publish All** in the **…** menu builds every app and doesn't touch IIS.

   Or choose **Publish** in an Environment card: the project goes into the Deploy card of the pad.
3. Right-click the card, then **App > Export as App…**. The window says how big the published files are and which settings in them
   look like passwords. The files go along as one zip file for each app, so the folder is quick to copy. Nothing in them is changed.

### Names

A folder called `Host`, `Api` or `Web` gets the name of the folder above it too, such as "Shop Host". Double-click a name, or press F2, to change it.
No two apps of a list have the same name.

### A publish folder

Choose one in the **…** menu of the card, for all apps, or under **Published** for one app. After every publish the files are
also copied to `<publish folder>\<name of the app>`, also when you publish from the Environment card. The card keeps its own copy of the
newest publish. Renaming an app renames its folder there, if the card made it. If the copy fails, the card says why
and the version is still in the card. The path stays on this PC: an export or a shared card doesn't have it.

### What is published at the same time

| Apps | How |
|---|---|
| .NET apps that share libraries, with the same configuration | The libraries are built once for all of them, then the apps at the same time |
| Apps that share nothing: other solutions, npm and Angular beside .NET | At the same time |
| The same app twice, two apps of one npm workspace, or one .NET solution in two configurations | One after the other, because they write the same files |
| .NET apps with something special: a target or program of your own in the project files, native AOT, Blazor WebAssembly, an own output folder | Alone, as `dotnet publish` does it. Those that share its libraries wait |

How many are built at once depends on the processors and the free memory of the PC, and builds run with a lower priority, so the PC stays usable.
With little free memory it is one at a time. A build that fails or is cancelled stops no other one. When a shared library does not build, only the
apps that need it fail, each with the compiler's error. The published files are the same as from a publish alone. All of this
is true for **Publish** in an Environment card too.

**Update** and **Deploy All…** put each app on IIS as soon as it is ready, and one that fails does not stop the others. The files
are copied and IIS is changed for one app after another: each change can be taken back only while nobody else changes IIS. The first
answers of the apps, which take longest, are waited for together, but not for apps that share a pool or are inside each other. Something else that you do in IIS on
the card meanwhile waits until these deploys are done.

### Clear what was published

**Clear Published** in the **…** menu of the card is for all apps of the list. Under **Published**, or with a right-click on an app, it is for that one
alone. With several apps chosen it is for those. It names every folder and its size, and what stays and why, and asks before it deletes. IIS is never touched.

| From | What goes | What stays |
|---|---|---|
| The publish folder | The app's folder there, for good | A folder with a file that you added or changed, or that Maswadda did not make |
| The source folders | `bin\…\publish` of a .NET app, and the output folder of an npm app, such as `dist`. Into the Recycle Bin | The source. Also a folder that git keeps, that looks like source, or that has a link in it, and one on a drive without a Recycle Bin |
| This card | The published files that the card keeps, for good. The app says "Not published" | The files of the version that IIS runs. Connect first when the app has a place in IIS. The backup in IIS is not touched |

An app that is being published or deployed is left out. **Cancel** under its line stops that one; the button above the apps stops all of them.

### Lists

The menu at the top of the card holds lists, such as "Test server" and "Customer". Each has its own apps, places and publish folder.

## On the server

The server needs IIS. ASP.NET Core apps also need Microsoft's
[Hosting Bundle](https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/hosting-bundle). The card says when one is missing, with a
link to Microsoft's page. It installs nothing.

1. Copy the whole exported folder to the server. Leave the zip files in it as they are: **Deploy** unpacks them into IIS. Export a *complete* app when the server has no .NET 10 Desktop Runtime.
2. Start the program. Windows asks for an administrator, because IIS does. If you say no, the card opens and shows **Connect**.
3. Choose **Deploy** on an app, or **Update** for all of them. The first time it asks where. The window lists every website, and the address
   is typed as you will open it:

   | Website | Address |
   |---|---|
   | A website of its own | A port that is free, such as `http://server:8081`, or a host name |
   | One that is there, such as Default Web Site | A path in it: `/shop`, or `/company/shop` to group apps |

   It also asks for the application pool: a new one, or one that is there. A new pool runs as its own account or as a service account. One that
   is there says whom it runs as and who shares it. The password goes to IIS and is not kept.

Something that no Deploy card made is replaced only after you say yes to its name. A copy of it is kept as the backup first, and its own folder
is not touched. "Remove from IIS" puts it back.

## Every day

| You want to | Do this |
|---|---|
| See how the apps are | Look at the card. It asks IIS while you can see it. **…**, **Refresh** asks at once |
| Find one | Type in the search box: a name, website, pool, or a state such as "stopped" or "waits" |
| Know why one does not run | The reason stands at its stop, with **Log** beside it |
| Do all that waits | **Update** at the top |
| Follow a publish or deploy | Choose the log while it runs. New lines come by themselves |
| Start, stop, restart, open in the browser, open its folder in IIS, see the log or the backup | Point at the app, or go to it with Tab. On a narrow card they are in its **…**. A button that can't be used says why |
| Do it for several | Click the first with Ctrl, then others with Ctrl or Shift. The buttons are above the apps |
| Start or stop everything | **…** at the top, **Start All** and **Stop All** |
| Change its environment, folder, place, pool, account or variables | Click its stop, then the value |
| Change its name | Double-click it, or press F2 |
| Deploy a version again | See "Deploy again" below |
| Put it into another application pool | Click **Live**, then its pool. Choose one that is there or **New Pool…**. No files are copied |
| Move it to another website | Drag it on the map (see "The map"), or click **Live**, then its place |
| Copy or duplicate it | Right-click the app |
| Take it off the card | Point at it and choose **×**, or press Delete on its line. IIS is not touched |
| Change the order | Drag it, or press Alt+Up or Alt+Down. The order holds among the apps that need something, and among the others |
| See and manage all websites and pools | Choose **IIS** at the top of the card. See "Websites and application pools" |
| Know whether a service account can log on | **Check login**. See "Check a service account" |

IIS starts and stops websites and pools, not single paths. So stopping an app under a shared website stops its pool, and the card names
what else is in that pool first.

## The map

**Map** at the top of the card shows the same apps where they are: each website is an area, and the bar at its left is a pool with the apps
in it. A pool that several apps share has a colour, the same in every website. Apps that are not in IIS yet stand above the websites.

| You want to | Do this |
|---|---|
| See all of an app, and what it can do | Click it. A right-click has its menu |
| Move an app to another website | Drag it there. Dropped on a pool of that website, it goes into that pool too. The window asks for the path, as it does from the menu |
| Put it into another pool of the same website | Drag it onto the pool. It asks first. No files are copied |
| Give a new app its place | Drag it onto a website. Nothing is deployed until you choose **Deploy** |
| See websites without your apps | The line under the map, "3 more websites". They also show while you drag |
| Do it without a mouse | Go to the app with Tab, open its menu with the menu key, then **Move To** or **Application Pool…** |

While you hold an app, the place under it says what a drop does, or why the app can't go there. Letting go anywhere else changes nothing.

## Websites and application pools

**IIS** at the top of the card lists every website and pool of the computer, also in an exported card. What no Deploy card made is marked
"other", and a change to it asks first.

| You want to | Do this |
|---|---|
| Find one | Type in the search box: a name, path, address or account |
| See only some | **Filter**: websites or pools, running, stopped or with problems, from Deploy cards or others |
| Group them | By website, by pool with the apps that run in it, or by state. The card remembers the filter and the grouping |
| Start, stop, recycle, open | The buttons on the line. **…** and a right-click have the rest |
| Change several | Click the first, then the others with Ctrl or Shift, or press Ctrl+A. The buttons are under the list, and one question names all of them |
| Change a pool | The arrow before its name: its account, its apps, when it starts, idle time-out, regular recycling and 32-bit. **Set** starts it anew. If that fails, it gets its old settings back |
| Change a website | The arrow before its name: addresses, folder, and the pool of each of its apps |
| Make one | **+ New** |
| Clear up | **…** at the top, **Delete unused pools…**. Those that no Deploy card made are not ticked |

A pool that something uses can't be deleted, and `DefaultAppPool` always stays: IIS puts new apps into it. An older administrator helper
doesn't know the pool settings and the login check; the card then says that it needs the newer one.

## Check a service account

| Where | What it checks |
|---|---|
| **Check login** beside the password box | What is typed. Nothing is saved |
| **Check login** in the menu or details of a pool | The password that IIS holds for it. You don't type it again |
| **…** at the top of the IIS view, **Check all accounts…** | Every service account in use, once each. It first says how many. Pools whose login fails turn red |

The answer is "The login works", or the reason why not: wrong password, locked, expired, disabled, must be changed, or no answer from the
domain.

- **A wrong password counts toward the lockout of the account.** So one click is one attempt, nothing is checked by itself, and what was wrong
  is not tried again until you type something else or set the account again.
- The helper reads the stored password from IIS, tries it and forgets it. It never gets to the card, a file or a log.
- The check starts nothing. It can't say whether Windows lets the account run a pool; the state of the pool says that.
- "May not log on this way" means that the password is right.
- A group managed account, whose name ends with `$`, has no password. The check only says whether it exists.

## Environment variables

Choose **Environment Variables…** in the **…** menu of the card. It works once an app of the list is published, and it scans only when you click it. For one
app, click **Live** and then its variables, or right-click it. The window lists the environment variables that the published
apps read. Each has a name, a box with its value and **Set**. What needs a value stands on top.

- It looks in the published files: in the app's program, in the libraries of its own solution, and for names such as `%NAME%` in settings files.
  So it works on a server too. After a new publish, scan again. Settings themselves, such as connection strings in `appsettings.json`, are not
  listed, and packages from others are not looked into. Angular and npm apps have their variables only while they are built, so theirs are
  read from the project. A name that an app puts together while it runs can't be found: add it below the list. You can paste `NAME=value`
  lines or a whole `.env` file.
- Some code asks only for Windows' own variables. A value for "These apps" does not reach it, so such a name is offered for **This computer**.
- A value that is not set yet comes from this PC: your user variable, then the system variable, then `launchSettings.json`. It is only a
  suggestion until you choose **Set**.
- **Deploy** never opens the window. It takes along what is set.

| Set for | Where it goes | When an app has it |
|---|---|---|
| These apps | The `web.config` of the installed copy | At once: the app starts again, and others of its pool can too. If it does not start, it gets its old values back |
| This computer | Windows' system variables. Every program sees them, and every user can read them | After IIS restarts |
| My user | The variables of your Windows user | Only when its pool runs as your account |

The window always opens for **These apps**. The box shows the value of the place that is chosen, and what you typed for a place is there again when
you come back to it. Windows has one variable of each name, so **This computer** and **My user** show one row for it, also when several apps
have their own value. An app's own value wins over both others, and the row says so. The window names the apps
that Set restarts. Current versions of Microsoft's ASP.NET Core module start the whole application pool again when a `web.config` changes,
older ones only that app, so it also names what shares the pool.

A value set for the card is for all apps of the list that the card shows, also those you deploy later. Each list has its own values, so
Test and Live can use different databases. **Duplicate…** starts the new list with the values of the old one, and a duplicated app keeps
its own values. Clearing the card takes its values away too, and Ctrl+Z brings them back. Right-click a variable to give one app its own value or
leave it out. An app's own value counts first, then the card's, then what the app's `web.config` brings. New versions, restoring the backup
and moving keep what is set.

**This computer** never changes `PATH` or another name that Windows needs. **Put Back the Old System Variable** stands under a value that a
Deploy card changed. IIS gives apps
the system variables that it had when it started, so a new value needs a restart of IIS, not only of the pool:
[Microsoft's page](https://learn.microsoft.com/aspnet/core/fundamentals/environments) says to stop its services with `net stop was /y` and
start them with `net start w3svc`, or to restart the server. The window offers **Restart IIS Now** and names every website that stops for a
moment. It never does this by itself, and the offer goes when IIS and Windows have the same values again.

An npm app has its variables in its result from the build on, and everybody who opens the page can read them. They are used when you
publish it, not in IIS. Angular's own values are in its environment files; choose one with **Environment**.

A **password or key** set for the card goes only to the apps that read its name, and the row names them. An app that has it without
reading it loses it with its next deploy or **Set**. When an app's code can't be looked into, for example a program that is one file, the row
says that it does not get the value; it keeps one that it has already. To give a secret to such an app, or to one that puts the name
together while it runs, open the variables of that app and set it there. On a card with one app it is always for that one.

Only the eye shows a password or key. **Set** and the choice of another place hide it again. They are shown as dots, and the card keeps them encrypted for your Windows user. In IIS they are plain text in the
`web.config`, which only administrators and the account of the app's pool can read. **Open its folder in IIS** lets your Windows user read
that folder too, with its `web.config`, until the next deploy. Apps that share a pool share that account, so each can
read the other's. Give an app with a password a pool of its own. An export holds only the names of secrets, unless you tick
**Include these secret values**.

## Where the files go

| The app is | Its usual folder |
|---|---|
| Under a website, such as `/shop` in Default Web Site | `C:\inetpub\wwwroot\shop`: the website's folder, wherever it is, and then the address of the app |
| At a website of its own, or below one that a Deploy card made | `C:\inetpub\Shop`, beside wwwroot |

The app runs from exactly this folder, and it is the same one after every deploy. If somebody else's files are in it already, they stay, and
the app gets a folder beside wwwroot, with a number behind its name when that one is taken too.

You can choose another folder. For all apps of the card: **…** at the top, **Folder in IIS**; each app gets a folder with its name in it. For one
app: click **Live** and type its **Folder**, or **Browse…**; the window that asks where a new app goes has it too. **Usual folder** goes back. It may
be on another drive. An app stays where it is until you choose something else, and moves with its next deploy.

Refused, each with the reason:

- a whole drive, Windows, Program Files and ProgramData, the folders of IIS itself, and Maswadda's own;
- the folder of another app or website, and one in it or around it;
- a folder that a website would show at another address than the app's own;
- a network folder, a link, a drive that can be taken out, or one that is not NTFS;
- a folder with files that no Deploy card put there.

What is behind it:

- A new version first runs from `C:\inetpub\Maswadda`, outside every website, while the one before is still in the folder. When it answers, the
  files from before become the backup in `C:\inetpub\Maswadda`, the new ones go into the folder, and IIS goes there. So the app starts twice in a
  deploy, IIS always has a complete folder, and other apps in its pool are not stopped but get new processes twice.
- If the files cannot go in, for example because an editor has one open, or the PC goes off, the app runs on from `C:\inetpub\Maswadda`. The card
  says so, and the next deploy tries again.
- A version that does not start leaves the one before in the folder, so **Restore** is back at once.
- The backup, half copies and the output of the apps are never in a website's folder. An app's own folder is closed for everybody but
  administrators and its pool. It is closed for the pool too until IIS has the app at its address, and again before IIS loses it.
- An app that an earlier Maswadda deployed runs on where it is, and moves with its next deploy. A card exported by an earlier Maswadda does not
  know this: export it again before you use it on the same server.
- When you remove an app, files that somebody added to its folder after the deploy stay there, for administrators only.

## Open its folder in IIS

Point at an app and choose the folder button, click **Live** and **Open** beside its folder, or use **Open Folder in IIS** in its menu. It opens the folder that IIS runs the app from.
Deployed folders are closed for everybody but administrators and the app's pool, so the click lets your Windows user read this one folder.
Every deploy closes the folder again until you click. To change files there, Windows asks for an administrator.

## Update

Publish again on your PC, export the card again and copy it to the server. The new copy finds what is installed and shows which
versions wait. Choose **Update**, or **Deploy** on one app. What IIS has already in this version comes only when you show the rest.

## Deploy again

You can deploy the version that IIS has already, as often as you like. Choose the quiet **Deploy** on its line, or right-click,
**Deploy Again…**. The question of the first deploy opens with the place and the pool it has now, and
you can change them, the account and the variables. **Update** has a tick for each such app when you show the rest.

- The files go into a clean folder, so nothing of the old one is mixed in. The old files are deleted only when the new ones have run.
- If the copy fails, or the app worked before and does not start now, what ran before goes on.
- Published files that somebody changed in the live folder since the deploy are as published again. The question and the update say how many
  there are and name some, and the update asks once more. What the app wrote itself stays, see [Files that the app writes](#files-that-the-app-writes).
- The backup stays as it is. It is not replaced by a copy of the same version.

## Files that the app writes

Uploads, a SQLite database, `App_Data`: files that came into the app's folder after its deploy go along into the version that runs next,
with every deploy, with **Restore**, and to another place. The steps say how many were kept.

- An app may only read its own folder, so by itself it can write nothing there. Give the account of its pool the right to write into the
  folders that need it, for example `App_Data`. That right goes along too. In another pool, give it again.
- A file at a path where the new version has one of its own does not go along, nor a published file that somebody changed on the server. A
  step names them as a warning, and the backup has them. So do not publish your database with the app, or it is replaced every time.
- The files are copied while the app still runs. Then it is closed for a moment (`app_offline.htm`, visitors get 503), so that a database is
  copied only when nobody writes to it any more, and the new version starts only when all is there. This happens only to apps that
  have such files. A new version that is not in its folder yet does it a second time, which on the same drive needs no copy.
- When a program does not let go of such a file, what ran before goes on, and the message names the file. The same when there is not
  enough space for the files: the deploy says so before it changes anything.
- **Restore** brings the newest files into the backup, also what the app deleted meanwhile is gone there. Only from a version that never
  started nothing is taken: the backup has its files as they were before it.
- Not carried over: the output of the app, which has a folder of its own, and links to other places.
- What a version from an earlier Maswadda, or an app that no Deploy card made, wrote itself is not known. Nothing goes along then, a warning
  says so, and the backup has all of it.

## "IIS has … from another card"

A card that was made anew does not know what an older card deployed. When IIS has an app with the same name or at the same place, the line
says so and **Open** opens it. **Use this one…** makes the line that app, after a question. Then don't use the other card for it any more.
Nothing changes in IIS, the card keeps its own published files, and Ctrl+Z takes it back. Without it, Deploy asks for a free place and never
replaces what another card put there.

If the app has a publish folder, its folder there still belongs to the app from before. Choose another folder or name, or the next
copy is refused.

## Go back

There is one version to go back to: the last one that worked. Every deploy keeps what IIS has at the app's place until then as the
backup, and replaces the backup from before. So the server has the live version and one backup, and the card has the newest publish.

Click **Live**. The backup stands there with its date. When a deploy fails, **Restore** also stands beside the reason.

- **Restore** puts the backup live. What ran until then becomes the backup, so you can go forth again. If it did not work, it is deleted,
  unless only it has something that was changed or written on the server.
- **Delete** deletes the backup after a question. The live version always stays.
- A version of a Deploy card is kept as it is on the disk, with what was changed in its folder. Deploying the same version again leaves the
  backup alone.
- What was there before Maswadda is copied. The copy leaves out the folders of other applications and virtual directories in it, and links.
  A restored one runs in the application pool that it had, with its own `web.config`. You can't set its environment variables here.
- What is live but did not start never replaces a backup that worked. A stopped app counts as working.
- If the copy can't be made, for example because the disk is full, the deploy stops and says why. IIS is unchanged.
- The same is true when a zip file of an exported card is damaged, for example because it was not copied to its end. Copy the folder again.
- The backup belongs to the place in IIS. An app that you move starts without one.

An older Maswadda kept two versions. They stay until the next deploy, which leaves one backup.

## Good to know

- Deleting or clearing the card never touches IIS. What is deployed goes on.
- Only http addresses can be added. An https address that is there stays as it is; add one with a certificate in IIS Manager.
- People you share the pad with see only the names and states.
- Nothing on the card can be deployed by an agent, a hook or an MCP client.
