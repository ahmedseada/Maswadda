using System.Globalization;
using System.Text;
using System.Text.Json;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>What only GitHub has on the card: the top line, branches, releases, comparisons and logs.</summary>
public sealed partial class GitHubRepository
{
    public bool HasTab(RepositoryTab tab) => true;

    public Task<RepositoryResult<RepositoryOverview>> GetOverviewAsync(RepositoryAddress repository, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        string root = Root(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            JsonElement json = (await api.GetAsync(Service, root, "Metadata: Read-only", ct).ConfigureAwait(false)).Json;
            string branch = json.Line("default_branch");
            int? pulls = null;
            RepositoryCheck? build = null;
            await Task.WhenAll(
                RepositoryJson.TryAsync(async () =>
                {
                    // One row to a page: the number of the last page is the number of rows.
                    RepositoryAnswer answer = await api.GetAsync(Service, $"{root}/pulls?state=open&per_page=1", PullRequests, ct).ConfigureAwait(false);
                    pulls = answer.LastPage ?? answer.Json.Each().Count();
                }),
                RepositoryJson.TryAsync(async () => build = (await api.GetAsync(Service, $"{root}/actions/runs?branch={Uri.EscapeDataString(branch)}&per_page=1", Actions, ct).ConfigureAwait(false)).Json
                    .Each("workflow_runs").Select(r => Check(r.Line("name"), r)).FirstOrDefault())).ConfigureAwait(false);

            // GitHub counts pull requests as issues here.
            int? issues = int.TryParse(json.Line("open_issues_count"), NumberStyles.None, CultureInfo.InvariantCulture, out int both) && pulls is { } p ? Math.Max(0, both - p) : null;
            return new RepositoryOverview(branch, build, issues, pulls, Methods(json));
        });
    }

    public Task<RepositoryResult<RepositoryText>> CompareAsync(RepositoryAddress repository, string target, string branch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            if (!RepositoryAction.IsRefName(target) || !RepositoryAction.IsRefName(branch))
            {
                throw new RepositoryException(RepositoryProblem.NotFound, "This is not a name for a branch.");
            }

            JsonElement json = (await api.GetAsync(
                Service, $"{Root(repository)}/compare/{Uri.EscapeDataString(target)}...{Uri.EscapeDataString(branch)}?per_page=100", Contents, ct).ConfigureAwait(false)).Json;
            (string text, bool isCut) = RepositoryJson.Text(Differences(json));
            return new RepositoryText(
                $"{branch} compared with {target}", $"{json.Line("ahead_by")} commits ahead, {json.Line("behind_by")} behind", text, isCut,
                $"{repository.WebAddress}/compare/{Segments(target)}...{Segments(branch)}");
        });
    }

    public Task<RepositoryResult<RepositoryText>> GetFailedLogAsync(RepositoryAddress repository, string buildId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        string root = Root(repository);
        string id = Uri.EscapeDataString(buildId);
        return RepositoryApi.ResultOfAsync(async () =>
        {
            JsonElement jobs = (await api.GetAsync(Service, $"{root}/actions/runs/{id}/jobs?per_page=100", Actions, ct).ConfigureAwait(false)).Json;
            JsonElement job = jobs.Each("jobs").FirstOrDefault(IsFailed);
            if (job.ValueKind != JsonValueKind.Object)
            {
                throw new RepositoryException(RepositoryProblem.NotFound, "No job of this build has failed.");
            }

            JsonElement step = job.Each("steps").FirstOrDefault(IsFailed);
            string jobId = Uri.EscapeDataString(job.Line("id"));
            (string text, bool isCut) = await api.GetLogEndAsync(Service, $"{root}/actions/jobs/{jobId}/logs", Actions, step.Date("started_at"), step.Date("completed_at"), ct).ConfigureAwait(false);
            string name = step.Line("name");
            return new RepositoryText(
                "Log of the failed step", name.Length > 0 ? $"{job.Line("name")} › {name}" : job.Line("name"), text, isCut, $"{repository.WebAddress}/actions/runs/{id}");
        });
    }

    private async Task<RepositoryResult<RepositoryDetails>> CompareWithMainAsync(RepositoryAddress repository, string branch, CancellationToken ct)
    {
        RepositoryResult<string> main = await RepositoryApi.ResultOfAsync(async () =>
            (await api.GetAsync(Service, Root(repository), "Metadata: Read-only", ct).ConfigureAwait(false)).Json.Line("default_branch")).ConfigureAwait(false);
        if (main.Value is not { } target)
        {
            return new(null, main.Problem, main.Message);
        }

        RepositoryResult<RepositoryText> text = await CompareAsync(repository, target, branch, ct).ConfigureAwait(false);
        return text.Value is { } differences
            ? new(new RepositoryDetails(BranchItem(repository, branch, isProtected: false), differences.Text, differences.IsCut, [differences.Heading, differences.Title], [], string.Empty))
            : new(null, text.Problem, text.Message);
    }

    private static bool IsFailed(JsonElement json) => ToneOf(json.Line("conclusion")) == RepositoryTone.Bad;

    private static string Differences(JsonElement json)
    {
        var text = new StringBuilder();
        foreach (JsonElement commit in json.Each("commits"))
        {
            text.Append(commit.Line("sha") is { Length: > 7 } sha ? sha[..7] : string.Empty).Append("  ").AppendLine(commit.At("commit", "message").Raw().Split('\n')[0]);
        }

        foreach (JsonElement file in json.Each("files"))
        {
            text.AppendLine().AppendLine($"{file.Line("filename")}  ({file.Line("status")}, +{file.Line("additions")} -{file.Line("deletions")})");
            if (text.Length <= RepositoryJson.MaxText)
            {
                text.AppendLine(file.At("patch").Raw());
            }
        }

        return text.ToString();
    }

    private static IReadOnlyList<RepositoryMergeMethod> Methods(JsonElement json)
    {
        // The answer names them only to people who may merge.
        RepositoryMergeMethod[] allowed =
        [
            .. new[] { ("allow_merge_commit", RepositoryMergeMethod.Merge), ("allow_squash_merge", RepositoryMergeMethod.Squash), ("allow_rebase_merge", RepositoryMergeMethod.Rebase) }
                .Where(m => json.At(m.Item1).ValueKind != JsonValueKind.False).Select(m => m.Item2)
        ];
        return allowed.Length > 0 ? allowed : [RepositoryMergeMethod.Merge, RepositoryMergeMethod.Squash, RepositoryMergeMethod.Rebase];
    }

    private static RepositoryItem Branch(RepositoryAddress repository, JsonElement json) => BranchItem(repository, json.Line("name"), json.IsTrue("protected"));

    private static RepositoryItem BranchItem(RepositoryAddress repository, string name, bool isProtected) =>
        new(name, string.Empty, "Branch", name, isProtected ? "Protected" : string.Empty, RepositoryTone.Neutral, string.Empty, null, [], $"{repository.WebAddress}/tree/{Segments(name)}");

    private static RepositoryItem Release(RepositoryAddress repository, JsonElement json)
    {
        string tag = json.Line("tag_name");
        bool isDraft = json.IsTrue("draft");
        (string state, RepositoryTone tone) = isDraft ? ("Draft", RepositoryTone.Neutral) : json.IsTrue("prerelease") ? ("Pre-release", RepositoryTone.Warning) : ("Published", RepositoryTone.Good);
        return new RepositoryItem(
            json.Line("id"), tag, "Release", json.Line("name") is { Length: > 0 } name ? name : tag, state, tone, json.Line("author", "login"), json.Date("created_at"), [],
            isDraft || !RepositoryAction.IsRefName(tag) ? $"{repository.WebAddress}/releases" : $"{repository.WebAddress}/releases/tag/{Segments(tag)}");
    }

    /// <summary>The name of a branch or tag in an address; its slashes stay.</summary>
    internal static string Segments(string name) => string.Join('/', name.Split('/').Select(Uri.EscapeDataString));
}
