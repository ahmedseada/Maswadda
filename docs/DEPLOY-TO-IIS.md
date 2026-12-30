# Deploy projects to IIS

The **Deploy** card holds your published projects, puts them on IIS and shows how they are. Export the card, copy it to a server,
and it does the same there.

## On your PC

1. Add a Deploy card and choose **Add**:
   - **Project Folder…** publishes a project on this PC and keeps the result in the card.
   - **Published Folder…** takes a folder that is published already, as it is.

   Or choose **Publish** in an Environment card: the project goes into the Deploy card of the pad.
2. Right-click the card, then **App > Export as App…**. The window says how big the published files are and which settings in them
   look like passwords. Settings files go along unchanged.

## On the server

The server needs IIS. ASP.NET Core projects also need Microsoft's
[Hosting Bundle](https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/hosting-bundle). The card says when one is missing, with a
link to Microsoft's page. It installs nothing.

1. Copy the whole exported folder to the server. Export a *complete* app when the server has no .NET 10 Desktop Runtime.
2. Start the program. Windows asks for an administrator, because IIS does. If you say no, the card opens and shows **Connect**.
3. Point at a project and choose **Deploy**. The first time it asks where:

   | Choice | Example |
   |---|---|
   | A website of its own | `http://server:8081`, or a host name |
   | Under Default Web Site | `/shop`, or `/company/shop` to group projects |
   | Under another website | the same, in a website that you pick |

   It also asks for the application pool: a new one, or one that is there and shared. A new pool runs as its own account or as a service
   account. The password goes to IIS and is not kept.

Something that no Deploy card made is replaced only after you say yes to its name. "Remove from IIS" puts it back.

## Every day

| You want to | Do this |
|---|---|
| See how the projects are | Look at the card. It asks IIS while you can see it. Right-click, **Refresh** asks at once |
| Know why one does not run | Click its red state, or open its log |
| Start, stop, open, see the log | Point at the project |
| Restart, move or remove it | Right-click the project |
| See all websites and pools | Choose **IIS** at the top of the card. What no Deploy card made is marked "other" |

IIS starts and stops websites and pools, not single paths. So stopping a project under a shared website stops its pool, and the card names
what else is in that pool first.

## Update

Publish again on your PC, export the card again and copy it to the server. The new copy finds what is installed and shows "New version, not
deployed". Choose **Deploy** or **Deploy all**.

## Go back

Point at a project and choose **Versions**. The live version and the two before it stay on the server; older ones are deleted by date.
**Switch back** makes one live again. You can delete an old version, but not the newest or the live one. After a project moves to another
place, its older versions are deployed again from the card.

## Good to know

- Deleting or clearing the card never touches IIS. What is deployed goes on.
- Only http addresses can be added. An https address that is there stays as it is; add one with a certificate in IIS Manager.
- People you share the pad with see only the names and states.
- Nothing on the card can be deployed by an agent, a hook or an MCP client.
