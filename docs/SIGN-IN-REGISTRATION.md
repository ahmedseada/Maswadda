# Register Maswadda at GitHub, GitLab and Microsoft

First GitHub, then [GitLab](#gitlab), then [Microsoft for Azure DevOps and Teams](#microsoft-for-azure-devops-and-teams).

Account cards sign in to GitHub in the browser with a **GitHub App**. You register it once. It needs no server and no
client secret. Until then the card says that sign-in is not set up, and a pasted token works.

## 1. Create the app

Open <https://github.com/settings/apps/new> (for an organisation: its Settings › Developer settings › GitHub Apps).

| Field | Value |
|---|---|
| GitHub App name | A free name, for example `Maswadda`. The app's address, `github.com/apps/NAME`, comes from it. |
| Homepage URL | The project's page, for example its GitHub address. |
| Callback URL | Leave empty. The device flow does not use it. |
| Expire user authorization tokens | **On**. Maswadda renews them. |
| Request user authorization (OAuth) during installation | Off |
| Enable Device Flow | **On** |
| Webhook › Active | **Off** |

## 2. Repository permissions

Set only these. Leave all others, and every organisation and account permission, at "No access".

| Permission | Access | Why |
|---|---|---|
| Metadata | Read-only | GitHub always sets it: the repository's name and main branch. |
| Issues | Read and write | List, create, comment, close, reopen. |
| Pull requests | Read and write | List, create, comment, approve. |
| Actions | Read and write | List builds, read a log, run again, stop. |
| Contents | Read and write | Merge, compare and create branches, list releases, create a draft release. |
| Commit statuses | Read-only | The checks of a pull request that other build systems report. |

Not asked for: Administration, Secrets, Members and Workflows. Without Workflows, GitHub may refuse to merge a pull request
or create a branch that changes files in `.github/workflows`; do that in the browser.

## 3. Who can install it

- **Only on this account**: for you alone. Other people can't use it.
- **Any account**: needed when others use Maswadda, or for repositories of another account or organisation.

You can change it later.

## 4. Put the client ID in Maswadda

After **Create GitHub App**, copy the **Client ID** (it starts with `Iv`). It is public. Do not create a client secret or a
private key: Maswadda uses neither.

- To try it: Settings › Integrations › **GitHub App client ID**, and **GitHub App name** (the `NAME` above).
- For every user: `DefaultClientId` and `DefaultAppName` in
  `src/Maswadda.Application/Repositories/RepositoryAccounts.cs`. The settings go before them.

## 5. Try it

1. On an Account card click **Sign in**, then **Open GitHub**, and type the code.
2. Point at the row, click **Repositories**, and choose the repositories that Maswadda may use. Without this step it sees
   only what is public.
3. On a Repository card open one of them. To change something, right-click the card and turn on **Allow Changes to …**.

If you change the permissions later, GitHub asks each user to accept them on the page of step 2.

# GitLab

Account cards sign in to GitLab in the browser with an **OAuth application**, by a code that the user types. It is public: no
secret. Until it is registered the card says so, and a pasted token works.

## 1. Create the application

- **gitlab.com**: your picture › **Edit profile** › **Access** › **Applications** › **Add new application**
  (<https://gitlab.com/-/user_settings/applications>). For a team, use the group's **Settings › Applications**.
- **Your own server**: the same pages there. An administrator can make one for everybody: **Admin › Applications ›
  New application**. Leave **Trusted** off, so that each user is asked.

| Field | Value |
|---|---|
| Name | `Maswadda` |
| Redirect URI | `http://127.0.0.1`. The code flow does not use it, but some versions want the field filled. |
| Confidential | **Off**. When it is on, GitLab asks for a secret and the sign-in fails. |
| Scopes | **api** only. Leave all others off. |
| Allowed grants, if the form has them | Device code (device authorization grant) **on** |

`api` is the least that works: GitLab has no smaller scope that can change an issue, merge request, pipeline, branch or
release. The user's role in each project still limits what is possible.

## 2. Put the application ID in Maswadda

Copy the **Application ID**. It is public. Do not copy the secret: Maswadda does not use it.

- gitlab.com, to try it: Settings › Integrations › **GitLab application ID**. For every user: `GitLabServers.DefaultClientId`
  in `src/Maswadda.Application/Repositories/RepositoryAccounts.cs`.
- Own server: first **GitLab server** (for example `git.example.com`), then **Application ID on your GitLab server**.

## 3. What an own server needs

- **HTTPS on port 443, at the root of its host**, with a certificate that Windows trusts. A company's own certificate
  authority must be installed in Windows. Maswadda has no switch to skip the check and does not use plain HTTP.
- **GitLab 17.9 or later** for the sign-in in the browser. 17.3 to 17.8 have it too unless an administrator turned it off. For an older
  server use a token.

**With a token instead:** on GitLab, **Edit profile › Access › Personal access tokens**. Scope `read_api` to read, or `api` to
allow changes too. Paste it in Settings › Integrations › **GitLab token**, or **Token for your GitLab server**.

# Microsoft, for Azure DevOps and Teams

Account cards sign in to Azure DevOps with a **work or school account** and an app at Microsoft Entra, by a code that the
user types. It is a public client: no secret. Until it is registered the card says so, and a pasted token works.

**Personal Microsoft accounts** (outlook.com, hotmail.com) can't sign in this way: Microsoft gives such apps no token for
Azure DevOps. They use a pasted token.

**Teams Chat cards** use the same app with a sign-in of their own, on the card. They need a work or school account too; there is no
pasted token for them.

## 1. Create the app

Open <https://entra.microsoft.com> › **Entra ID** › **App registrations** › **New registration**.

| Field | Value |
|---|---|
| Name | `Maswadda` |
| Supported account types | **Multiple Entra ID tenants**, so that people of any organization can use it. For your own organization alone: **Single tenant only**; then type its tenant in Maswadda too. |
| Redirect URI | Leave empty. The code flow does not use it. |

Then in the app:

| Page | Set |
|---|---|
| Authentication › Advanced settings › **Allow public client flows** | **Yes**, then **Save**. Without it Microsoft asks for a secret. |
| API permissions › Add a permission › **Azure DevOps** › **Delegated permissions** | `vso.work_write`, `vso.code_write`, `vso.build_execute` |
| API permissions › Add a permission › **Microsoft Graph** › **Delegated permissions** | `Chat.Read`, `ChatMessage.Send`, `User.Read`, `offline_access`. Only for Teams Chat cards. |
| Certificates & secrets | Nothing. Maswadda uses no secret. |

| Permission | Why |
|---|---|
| `vso.work_write` | List, create, comment, close and reopen work items. |
| `vso.code_write` | Pull requests: list, create, comment, approve, complete. Branches: list, compare, create. |
| `vso.build_execute` | List builds, read a log, run again, cancel. |
| `Chat.Read` | The user's own chats and their messages. |
| `ChatMessage.Send` | Send a message as the user. |
| `User.Read` | The name on the card, and which messages are the user's own. |

The three for Azure DevOps also read; there Maswadda asks besides for `openid`, `profile` (the name on the card) and `offline_access` (to renew the
sign-in). For Teams it asks for `offline_access` besides. The user's own rights still limit what is possible.

## 2. Put the application ID in Maswadda

Copy the **Application (client) ID** from **Overview**. It is public.

- To try it: Settings › Integrations › **Microsoft application ID**, and for a single-tenant app **Microsoft tenant**.
- For every user: `AzureDevOpsRegistration.DefaultClientId` in `src/Maswadda.Application/Repositories/RepositoryAccounts.cs`.

## 3. What an organization can forbid

- **Consent**: an administrator may have to approve the app first.
- **Codes**: Microsoft advises organizations to block sign-in by code (Conditional Access › Authentication flows). Then the
  sign-in fails, or ends later, and Maswadda says so.

For Azure DevOps a pasted token works in both cases, if the organization allows tokens. For Teams there is no other way.

**Take the right away:** <https://myapps.microsoft.com>, the app's menu › **Manage your application** › **Revoke**. A new app
shows there only when **Enterprise apps › Maswadda › Properties › Visible to users** is **Yes**.
