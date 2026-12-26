using System.Globalization;
using System.Text;
using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>Branches, comparisons, logs and the top of the card.</summary>
public sealed partial class AzureDevOpsRepository
{
    private const string Heads = "refs/heads/";
    private const int ComparedFiles = 200;

    /// <summary>Main branch and its last build. Azure DevOps gives no number of open work items or pull requests without listing them.</summary>
    public Task<RepositoryResult<RepositoryOverview>> GetOverviewAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            JsonElement json = await ReadAsync(api, $"{RepositoryRoot(repository)}?{Version}", Code, ct).ConfigureAwait(false);
            string main = json.Line("defaultBranch");
            RepositoryCheck? build = null;
            await RepositoryJson.TryAsync(async () => build = (await ReadAsync(
                    api,
                    $"{Root(repository)}/_apis/build/builds?repositoryId={Uri.EscapeDataString(json.Line("id"))}&repositoryType=TfsGit&branchName={Uri.EscapeDataString(main)}&queryOrder=queueTimeDescending&$top=1&{Version}",
                    Build, ct).ConfigureAwait(false))
                .Each("value").Select(b => Check(b.Line("definition", "name"), b.Line("status"), b.Line("result"))).FirstOrDefault()).ConfigureAwait(false);
            return new RepositoryOverview(Branch(main), build, null, null, Enum.GetValues<RepositoryMergeMethod>());
        });
    }

    public Task<RepositoryResult<RepositoryText>> CompareAsync(RepositoryAddress repository, string target, string branch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(() => CompareNowAsync(repository, target, branch, ct));
    }

    public Task<RepositoryResult<RepositoryText>> GetFailedLogAsync(RepositoryAddress repository, string buildId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        string id = Uri.EscapeDataString(buildId);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            JsonElement[] records = [.. (await ReadAsync(api, $"{Root(repository)}/_apis/build/builds/{id}/timeline?{Version}", Build, ct).ConfigureAwait(false)).Each("records")];
            JsonElement step = records.Where(r => r.Line("type") == "Task" && r.Line("result") == "failed" && r.Line("log", "id").Length > 0).OrderBy(r => r.Date("finishTime") ?? DateTimeOffset.MaxValue).FirstOrDefault();
            if (step.ValueKind != JsonValueKind.Object)
            {
                throw new RepositoryException(RepositoryProblem.NotFound, "No step of this build has failed with a log. Its file may have a mistake: open it in the browser.");
            }

            string job = records.FirstOrDefault(r => r.Line("id") == step.Line("parentId")).Line("name");
            (string text, bool isCut) = await api.GetLogEndAsync(
                Service, $"{Root(repository)}/_apis/build/builds/{id}/logs/{Uri.EscapeDataString(step.Line("log", "id"))}?{Version}", Build, null, null, ct).ConfigureAwait(false);
            return new RepositoryText(
                "Log of the failed step", job.Length > 0 ? $"{job} › {step.Line("name")}" : step.Line("name"), text, isCut, $"{repository.ProjectAddress}/_build/results?buildId={id}&view=logs");
        });
    }

    /// <summary>
    /// The user of the sign-in or token in this organization. The answer is described in Microsoft's client libraries
    /// (ConnectionData), not in the REST reference; the documented profile has no id for one organization.
    /// </summary>
    internal static async Task<(string Id, string Name)> WhoAsync(RepositoryApi api, RepositoryAddress repository, CancellationToken ct)
    {
        if (!await api.HasTokenAsync(RepositoryService.AzureDevOps, ct).ConfigureAwait(false))
        {
            throw new RepositoryException(RepositoryProblem.NeedsToken, "Sign in to Azure DevOps on an Account card first, or set a token in Settings › Integrations.");
        }

        JsonElement user = (await ReadAsync(api, $"{Uri.EscapeDataString(repository.Owner)}/_apis/connectionData?connectOptions=none&api-version=7.1-preview.1", "User Profile (Read)", ct).ConfigureAwait(false)).At("authenticatedUser");
        string account = user.Line("properties", "Account", "$value");
        string name = account.Length > 0 && account != "Anonymous" ? account : user.Line("providerDisplayName");
        return Guid.TryParse(user.Line("id"), out Guid id) && id != Guid.Empty && name.Length > 0 && name != "Anonymous"
            ? (id.ToString(), name)
            : throw new RepositoryException(RepositoryProblem.Failed, "Azure DevOps did not say which account this is. Try again.");
    }

    internal static async Task<JsonElement> ReadAsync(RepositoryApi api, string path, string right, CancellationToken ct) =>
        (await api.GetAsync(RepositoryService.AzureDevOps, path, right, ct).ConfigureAwait(false)).Json;

    /// <summary>The newest commit of a branch, or nothing when there is no such branch.</summary>
    internal static async Task<string> CommitOfAsync(RepositoryApi api, RepositoryAddress repository, string branch, CancellationToken ct) =>
        (await ReadAsync(api, $"{RepositoryRoot(repository)}/refs?filter={Uri.EscapeDataString($"heads/{branch}")}&$top=100&{Version}", Code, ct).ConfigureAwait(false))
        .Each("value").FirstOrDefault(r => r.At("name").Raw() == Heads + branch).Line("objectId");

    /// <summary>Whether a state of this category means that the work is over.</summary>
    internal static bool IsClosed(string? category) => category is "Completed" or "Removed";

    internal static string BranchAddress(RepositoryAddress repository, string branch) => $"{repository.WebAddress}?version=GB{Uri.EscapeDataString(branch)}";

    private async Task<RepositoryPage> BranchesAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct)
    {
        string from = query.Start is { } start ? $"&continuationToken={Uri.EscapeDataString(start)}" : string.Empty;
        RepositoryAnswer answer = await api.GetAsync(Service, $"{RepositoryRoot(repository)}/refs?filter=heads/&$top={PageSize}{from}&{Version}", Code, ct).ConfigureAwait(false);
        return new RepositoryPage(
            [.. answer.Json.Each("value").Select(r => BranchItem(repository, Branch(r.Line("name")), r.IsTrue("isLocked")))], answer.ContinuationToken is { Length: > 0 } next && next != query.Start ? next : null);
    }

    private async Task<RepositoryDetails> BranchAsync(RepositoryAddress repository, string branch, CancellationToken ct)
    {
        string main = Branch((await ReadAsync(api, $"{RepositoryRoot(repository)}?{Version}", Code, ct).ConfigureAwait(false)).Line("defaultBranch"));
        RepositoryText compared = await CompareNowAsync(repository, main, branch, ct).ConfigureAwait(false);
        return new RepositoryDetails(BranchItem(repository, branch, isLocked: false), compared.Text, compared.IsCut, [compared.Heading, compared.Title], [], string.Empty);
    }

    /// <summary>The changed files by name: Azure DevOps has no call that gives the changed lines.</summary>
    private async Task<RepositoryText> CompareNowAsync(RepositoryAddress repository, string target, string branch, CancellationToken ct)
    {
        if (!RepositoryAction.IsRefName(target) || !RepositoryAction.IsRefName(branch))
        {
            throw new RepositoryException(RepositoryProblem.NotFound, "This is not a name for a branch.");
        }

        (string from, string to) = (Uri.EscapeDataString(target), Uri.EscapeDataString(branch));
        JsonElement json = await ReadAsync(
            api, $"{RepositoryRoot(repository)}/diffs/commits?baseVersion={from}&baseVersionType=branch&targetVersion={to}&targetVersionType=branch&diffCommonCommit=true&$top={ComparedFiles}&{Version}", Code, ct).ConfigureAwait(false);
        var files = new StringBuilder();
        foreach (JsonElement change in json.Each("changes").Where(c => !c.At("item").IsTrue("isFolder")))
        {
            files.AppendLine(CultureInfo.InvariantCulture, $"{change.Line("item", "path").TrimStart('/')}  ({RepositoryJson.Words(change.Line("changeType")).ToLowerInvariant()})");
        }

        (string text, bool isCut) = RepositoryJson.Text(files.ToString());
        string behind = json.Line("behindCount") is { Length: > 0 } count and not "0" ? $", {count} behind" : string.Empty;
        return new RepositoryText(
            $"{branch} compared with {target}", $"{(json.Line("aheadCount") is "1" ? "1 commit" : $"{json.Line("aheadCount")} commits")} ahead{behind}", text,
            isCut || json.At("allChangesIncluded").ValueKind == JsonValueKind.False, $"{repository.WebAddress}/branchCompare?baseVersion=GB{from}&targetVersion=GB{to}");
    }

    private static RepositoryItem BranchItem(RepositoryAddress repository, string name, bool isLocked) =>
        new(name, string.Empty, "Branch", name, isLocked ? "Locked" : string.Empty, RepositoryTone.Neutral, string.Empty, null, [], BranchAddress(repository, name));
}
