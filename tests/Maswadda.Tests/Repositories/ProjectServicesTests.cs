using System.Net.Http;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Infrastructure.Repositories;
using Xunit;

namespace Maswadda.Tests.Repositories;

/// <summary>A sprint, a board and issues by milestone, and their changes, against services in memory.</summary>
public sealed class ProjectServicesTests
{
    private const string Azure = AzureDevOpsKit.Root;
    private static readonly string GitLab = GitLabKit.Root();
    private readonly List<RepositoryPlan> _asked = [];

    [Theory]
    [InlineData("https://dev.azure.com/fabrikam/My%20Project", "https://dev.azure.com/fabrikam/My%20Project/_sprints")]
    [InlineData("https://user:token@dev.azure.com/fabrikam/Web/_git/tools", "https://dev.azure.com/fabrikam/Web/_sprints")]
    [InlineData("https://fabrikam.visualstudio.com/DefaultCollection/Web/_workitems", "https://dev.azure.com/fabrikam/Web/_sprints")]
    [InlineData("https://dev.azure.com/fabrikam/Web/_sprints/taskboard/Team%20A/Web/Sprint%201", "https://dev.azure.com/fabrikam/Web/_sprints/taskboard/Team%20A")]
    [InlineData("https://dev.azure.com/fabrikam/Web/_boards/board/t/Team%20A/Stories", "https://dev.azure.com/fabrikam/Web/_sprints/taskboard/Team%20A")]
    [InlineData("https://dev.azure.com/fabrikam/_git/tools", "https://dev.azure.com/fabrikam/tools/_sprints")]
    [InlineData("https://dev.azure.com/fabrikam", null)]
    [InlineData("https://dev.azure.com/fabrikam/_settings", null)]
    [InlineData("https://dev.azure.com/fabrikam/Web/_boards/board/t/a%2F..%2Fb/Stories", null)]
    [InlineData("https://gitlab.com/octo/web/tools/-/boards/12?label=x", "https://gitlab.com/octo/web/tools/-/boards/12")]
    [InlineData("https://gitlab.com/octo/web/tools", "https://gitlab.com/octo/web/tools/-/boards")]
    [InlineData("https://gitlab.com/groups/octo/-/boards", null)]
    [InlineData("https://git.example.com/octo/tools", null)]
    [InlineData("https://github.com/octo/tools/milestone/3", "https://github.com/octo/tools/milestones")]
    [InlineData("https://github.com/orgs/octo/projects/3", null)]
    [InlineData("https://example.com/a/b", null)]
    public void Addresses_KeepOnlyTheProjectAndItsBoard(string text, string? expected)
    {
        ProjectAddress? project = ProjectAddress.Parse(text);
        Assert.Equal(expected, project?.WebAddress);
        Assert.Equal(project, ProjectAddress.ParseStored(expected));
    }

    [Fact]
    public void TheCard_StoresTheAddressAndTheFilters_AndNothingElse()
    {
        var core = new ProjectElementCore();
        core.SetProject(ProjectAddress.Parse("https://name:secret@dev.azure.com/fabrikam/Web"));
        core.SetColumn("s:Doing");
        core.SetMine(true);
        string stored = core.Save()!;
        Assert.DoesNotContain("secret", stored, StringComparison.Ordinal);
        Assert.Equal(core.Data, ProjectElementCore.Load(stored).Data);
        Assert.Equal("https://dev.azure.com/fabrikam/Web/_sprints", core.ToPlainText());
        Assert.Null(ProjectElementCore.Load("""{"address":"https://example.com/x","column":"a"}""").Data.Column);

        // Another GitLab server is shown by its name; nothing is sent to it.
        Assert.Equal("git.example.com", ProjectElementCore.Load("""{"address":"https://git.example.com/a/b/-/boards"}""").Project?.Repository.Server);
    }

    [Fact]
    public async Task Azure_ShowsTheCurrentSprintByState_AndMovesAlongTheTypesOwnSteps()
    {
        using var kit = new AzureDevOpsKit();
        await kit.SignInAsync();
        SprintOf(kit.Web);
        var port = new AzureDevOpsProject(kit.Api);
        ProjectAddress project = ProjectAddress.Parse($"{Azure}/_sprints/taskboard/Team%20A")!;
        ProjectBoard board = (await port.GetBoardAsync(project)).Value!;
        Assert.StartsWith("Sprint 12 · ", board.Title, StringComparison.Ordinal);
        Assert.Equal(["New", "To Do", "Doing", "Done"], board.Columns.Select(c => c.Name)); // no states of test plans, and none that remove

        RepositoryPage page = (await port.GetPageAsync(project, board, new ProjectQuery(board.Columns[0], Mine: true, Search: "o'clock"))).Value!;
        Assert.Equal(("#7", "New", "Sam", "Bug"), (page.Items[0].Number, page.Items[0].State, page.Items[0].Author, page.Items[0].Kind));
        string asked = kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Post).Body;
        Assert.All(["Web\\\\Sprint 12", "[System.State] = ", "@Me", "CONTAINS", "o\\u0027\\u0027clock"], part => Assert.Contains(part, asked, StringComparison.Ordinal));

        await port.GetPageAsync(project, board, new ProjectQuery(null));
        Assert.Contains("NOT IN (\\u0027Removed\\u0027)", kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Post).Body, StringComparison.Ordinal);

        ProjectDetails details = (await port.GetDetailsAsync(project, board, "7")).Value!;
        Assert.Equal(["Doing"], details.Moves.Select(m => m.Name)); // a bug can't be "To Do", and removing stays on Azure's page
        kit.Web.On(HttpMethod.Patch, $"{Azure}/_apis/wit/workitems/7?", _ => FakeGitHub.Json("{}"));
        Assert.Equal("Work item #7 is now “Doing”.", (await RunAsync(kit.Control, project, Move("7", details.Column, details.Moves[0]))).Value?.Message);
        Assert.Contains("State: New → Doing", _asked[^1].Message, StringComparison.Ordinal);
        string sent = kit.Web.Snapshot().Single(r => r.Method == HttpMethod.Patch).Body;
        Assert.Contains("""{"op":"test","path":"/rev","value":4},{"op":"add","path":"/fields/System.State","value":"Doing"}""", sent, StringComparison.Ordinal);

        RepositoryResult<RepositoryDone> refused = await RunAsync(kit.Control, project, Move("7", details.Column, new("s:Done", "Done")));
        Assert.Equal("A Bug can't go from “New” to “Done” in this project.", refused.Message);
        Assert.Single(_asked);

        Assert.Equal("Work item #7 is assigned to sara@fabrikam.com.", (await RunAsync(kit.Control, project, Assign("7"))).Value?.Message);
        Assert.Contains("Assigned to: Sam → sara@fabrikam.com", _asked[^1].Message, StringComparison.Ordinal);

        kit.Web.Get($"{Azure}/_apis/wit/workitemtypecategories/Microsoft.RequirementCategory?", """{"defaultWorkItemType":{"name":"Bug"}}""");
        kit.Web.Post($"{Azure}/_apis/wit/workitems/$Bug?", """{"id":9}""");
        await RunAsync(kit.Control, project, new RepositoryAction(RepositoryActionKind.CreateIssue) { Title = "New one", Sprint = board.Sprint });
        Assert.Contains("Sprint: Web\\Sprint 12", _asked[^1].Message, StringComparison.Ordinal);
        Assert.Contains("""{"op":"add","path":"/fields/System.IterationPath","value":"Web\\Sprint 12"}""", kit.Web.Snapshot().Last(r => r.Address.AbsoluteUri.Contains("$Bug", StringComparison.Ordinal)).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Azure_WithoutACurrentSprint_ShowsWhatIsOpen()
    {
        using var kit = new AzureDevOpsKit();
        await kit.SignInAsync();
        SprintOf(kit.Web);
        kit.Web.Get($"{Azure}/_apis/work/teamsettings/iterations?", """{"value":[]}""");
        var port = new AzureDevOpsProject(kit.Api);
        ProjectAddress project = ProjectAddress.Parse(Azure)!;
        ProjectBoard board = (await port.GetBoardAsync(project)).Value!;
        Assert.Equal(("No current sprint: all open work items", string.Empty), (board.Title, board.Sprint));
        Assert.NotNull((await port.GetPageAsync(project, board, new ProjectQuery(null))).Value);
        string asked = kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Post).Body;
        Assert.DoesNotContain("IterationPath", asked, StringComparison.Ordinal);
        Assert.Contains("Done", asked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GitLab_ShowsAnIssueBoard_AndAMoveChangesTheLabels()
    {
        using var kit = new GitLabKit();
        await kit.SignInAsync();
        const string Issue = """{"id":70,"iid":7,"title":"Crash","state":"opened","author":{"username":"lee"},"assignees":[{"username":"sam"}],"labels":["bug","To do"]}""";
        const string Rest = """{"id":80,"iid":8,"title":"Later","state":"opened","labels":["bug"]}""";
        kit.Web.Get($"{GitLab}/boards?", """[{"id":1,"name":"Development","lists":[{"id":2,"label":{"name":"Doing"},"position":2},{"id":1,"label":{"name":"To do"},"position":1},{"id":3,"label":null,"position":0}]}]""");
        kit.Web.Get($"{GitLab}/issues?", $"[{Issue},{Rest}]");
        kit.Web.Get($"{GitLab}/issues/7", Issue);
        kit.Web.Get($"{GitLab}/labels/Doing", """{"id":5,"name":"Doing"}""");
        var port = new GitLabProject(kit.Api);
        ProjectAddress project = ProjectAddress.Parse("https://gitlab.com/octo/web/tools")!;
        ProjectBoard board = (await port.GetBoardAsync(project)).Value!;
        Assert.Equal(("Board Development", "Open|To do|Doing|Closed"), (board.Title, string.Join('|', board.Columns.Select(c => c.Name))));

        Assert.Equal([("#7", "To do", "sam"), ("#8", "Open", "")], (await port.GetPageAsync(project, board, new ProjectQuery(null))).Value!.Items.Select(i => (i.Number, i.State, i.Author)));
        Assert.Equal("#8", Assert.Single((await port.GetPageAsync(project, board, new ProjectQuery(board.Columns[0], Search: "la&ter"))).Value!.Items).Number);
        Assert.Contains("state=opened&not[labels]=To do,Doing&search=la&ter&in=title", Uri.UnescapeDataString(kit.Web.Snapshot()[^1].Address.Query), StringComparison.Ordinal);

        ProjectDetails details = (await port.GetDetailsAsync(project, board, "7")).Value!;
        Assert.Equal(["Open", "Doing", "Closed"], details.Moves.Select(m => m.Name));
        kit.Web.On(HttpMethod.Put, $"{GitLab}/issues/7", _ => FakeGitHub.Json("{}"));
        Assert.NotNull((await RunAsync(kit.Control, project, Move("7", details.Column, details.Moves[1]))).Value);
        Assert.Contains("To do → Doing (without the label To do, with the label Doing)", _asked[^1].Message, StringComparison.Ordinal);
        Assert.Equal("""{"add_labels":"Doing","remove_labels":"To do"}""", kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Put).Body);

        // A list whose label was deleted meanwhile: GitLab would make the label again.
        Assert.Contains("no label “Gone”", (await RunAsync(kit.Control, project, Move("7", details.Column, new("l:Gone", "Gone")))).Message, StringComparison.Ordinal);

        kit.Web.Get("https://gitlab.com/api/v4/user", """{"id":3,"username":"sara"}""");
        await RunAsync(kit.Control, project, Assign("7"));
        Assert.Contains("Assigned to: sam → sara", _asked[^1].Message, StringComparison.Ordinal);
        Assert.Equal("""{"assignee_ids":[3]}""", kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Put).Body);

        kit.Web.Get($"{GitLab}/issues?scope=created_by_me", "[]");
        kit.Web.Post($"{GitLab}/issues", """{"iid":9}""");
        await RunAsync(kit.Control, project, new RepositoryAction(RepositoryActionKind.CreateIssue) { Title = "New", To = board.Columns[2] });
        Assert.Equal("""{"title":"New","description":"","labels":"Doing"}""", kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Post).Body);

        kit.Web.Get("https://gitlab.com/api/v4/projects?membership=true", """[{"path_with_namespace":"octo/web/tools"},{"path_with_namespace":"octo/other"}]""");
        Assert.Equal(["octo/web/tools", "octo/other"], (await port.GetMineAsync(RepositoryService.GitLab)).Value!.Select(p => p.Label));
    }

    [Fact]
    public async Task GitHub_ShowsIssuesByMilestone_AndSaysWhenGitHubDropsAChange()
    {
        using var kit = new GitHubKit();
        await kit.SignInAsync();
        const string Issue = """{"id":40,"number":4,"title":"Add it","state":"open","user":{"login":"lee"},"assignees":[{"login":"sam"}],"milestone":{"number":2,"title":"v1"},"labels":[]}""";
        const string Moved = """{"id":40,"number":4,"title":"Add it","state":"open","assignees":[{"login":"sam"},{"login":"sara"}],"milestone":{"number":3,"title":"v2"}}""";
        const string Repository = "/repos/octo/tools";
        kit.Web.Get("/user", """{"login":"sara"}""");
        kit.Web.Get($"{Repository}/milestones?", """[{"number":2,"title":"v1"},{"number":3,"title":"v2"}]""");
        kit.Web.Get($"{Repository}/milestones/3", """{"number":3,"title":"v2"}""");
        kit.Web.Get($"{Repository}/issues?", $$$"""[{{{Issue}}},{"number":5,"title":"A pull request","state":"open","pull_request":{}}]""");
        kit.Web.Get($"{Repository}/issues/4", Issue);
        kit.Web.Get("/search/issues?", $$$"""{"items":[{{{Issue}}}]}""");
        var port = new GitHubProject(kit.Api);
        ProjectAddress project = ProjectAddress.Parse("https://github.com/octo/tools")!;
        ProjectBoard board = (await port.GetBoardAsync(project)).Value!;
        Assert.Equal(["v1", "v2", "No milestone", "Closed"], board.Columns.Select(c => c.Name));

        RepositoryItem row = Assert.Single((await port.GetPageAsync(project, board, new ProjectQuery(board.Columns[0], Mine: true))).Value!.Items);
        Assert.Equal(("#4", "v1", "sam"), (row.Number, row.State, row.Author));
        Assert.Contains("state=open&milestone=2&assignee=sara", kit.Web.Snapshot()[^1].Address.Query, StringComparison.Ordinal);
        await port.GetPageAsync(project, board, new ProjectQuery(board.Columns[2], Search: "x\" repo:evil/other"));
        Assert.Contains("q=\"x  repo:evil/other\" in:title is:issue repo:octo/tools state:open no:milestone", Uri.UnescapeDataString(kit.Web.Snapshot()[^1].Address.Query), StringComparison.Ordinal);

        ProjectDetails details = (await port.GetDetailsAsync(project, board, "4")).Value!;
        Assert.Equal(["v2", "No milestone", "Closed"], details.Moves.Select(m => m.Name));
        kit.Web.On(HttpMethod.Patch, $"{Repository}/issues/4", _ => FakeGitHub.Json(Issue));
        Assert.Contains("left the milestone as it was", (await RunAsync(kit.Control, project, Move("4", details.Column, details.Moves[0]))).Message, StringComparison.Ordinal);
        kit.Web.On(HttpMethod.Patch, $"{Repository}/issues/4", _ => FakeGitHub.Json(Moved));
        Assert.NotNull((await RunAsync(kit.Control, project, Move("4", details.Column, details.Moves[0]))).Value);
        Assert.Contains("Milestone: v1 → v2", _asked[^1].Message, StringComparison.Ordinal);
        Assert.Equal("""{"milestone":3}""", kit.Web.Snapshot().Last(r => r.Method == HttpMethod.Patch).Body);

        kit.Web.Post($"{Repository}/issues/4/assignees", Issue);
        Assert.Equal(RepositoryProblem.NoAccess, (await RunAsync(kit.Control, project, Assign("4"))).Problem);
        kit.Web.Post($"{Repository}/issues/4/assignees", Moved);
        Assert.NotNull((await RunAsync(kit.Control, project, Assign("4"))).Value);

        kit.Web.Post($"{Repository}/issues", """{"number":6}""");
        RepositoryResult<RepositoryDone> made = await RunAsync(kit.Control, project, new RepositoryAction(RepositoryActionKind.CreateIssue) { Title = "New", To = board.Columns[1] });
        Assert.Contains("In: v2", _asked[^1].Message, StringComparison.Ordinal);
        Assert.Contains("without the milestone", made.Value!.Message, StringComparison.Ordinal);

        kit.Web.Get("/user/repos?", """[{"full_name":"octo/tools"},{"full_name":"../x"}]""");
        Assert.Equal("octo/tools", Assert.Single((await port.GetMineAsync(RepositoryService.GitHub)).Value!).Label);
    }

    [Fact]
    public async Task WithoutASignIn_NoProjectsAreAskedFor()
    {
        using var kit = new GitHubKit();
        Assert.Equal(RepositoryProblem.NeedsToken, (await new GitHubProject(kit.Api).GetMineAsync(RepositoryService.GitHub)).Problem);
        Assert.Equal(RepositoryProblem.NeedsToken, (await new GitLabProject(kit.Api).GetMineAsync(RepositoryService.GitLab)).Problem);
        Assert.Empty(kit.Web.Snapshot());
    }

    /// <summary>A sprint of "My Project" with one bug and one story.</summary>
    internal static void SprintOf(FakeGitHub web)
    {
        const string Sprint = """{"value":[{"id":"a","name":"Sprint 12","path":"Web\\Sprint 12","attributes":{"startDate":"2026-12-14T00:00:00Z","finishDate":"2026-12-27T00:00:00Z","timeFrame":"current"}}]}""";
        const string Bug = """{"id":7,"rev":4,"fields":{"System.WorkItemType":"Bug","System.Title":"Crash at start when the settings are empty","System.State":"New","System.CreatedBy":{"displayName":"Lee"},"System.AssignedTo":{"displayName":"Sam","uniqueName":"sam@fabrikam.com"},"System.IterationPath":"Web\\Sprint 12","Microsoft.VSTS.TCM.ReproSteps":"<div>1. Start<br>2. Look</div>"}}""";
        const string Story = """{"id":6,"fields":{"System.WorkItemType":"User Story","System.Title":"خلل في قائمة الملفات","System.State":"Doing","System.CreatedBy":{"displayName":"Sam"},"System.AssignedTo":{"displayName":"سارة"}}}""";
        const string States = """[{"name":"New","category":"Proposed"},{"name":"Doing","category":"InProgress"},{"name":"Done","category":"Completed"},{"name":"Removed","category":"Removed"}]""";
        web.Get($"{Azure}/Team%20A/_apis/work/teamsettings/iterations?", Sprint);
        web.Get($"{Azure}/_apis/work/teamsettings/iterations?", Sprint);
        web.Get($"{Azure}/_apis/wit/workitemtypecategories?", """{"value":[{"referenceName":"Microsoft.BugCategory","workItemTypes":[{"name":"Bug"}]},{"referenceName":"Microsoft.TaskCategory","workItemTypes":[{"name":"Task"}]},{"referenceName":"Microsoft.TestPlanCategory","workItemTypes":[{"name":"Test Plan"}]}]}""");
        web.Get($"{Azure}/_apis/wit/workitemtypes?", $$$"""{"value":[{"name":"Bug","states":{{{States}}}},{"name":"Task","states":[{"name":"To Do","category":"Proposed"},{"name":"Done","category":"Completed"}]},{"name":"Test Plan","states":[{"name":"Inactive","category":"Completed"}]}]}""");
        web.Get($"{Azure}/_apis/wit/workitemtypes/Bug?", $$$"""{"name":"Bug","states":{{{States}}},"transitions":{"New":[{"to":"New"},{"to":"Doing"},{"to":"Removed"}],"Doing":[{"to":"New"},{"to":"Done"}]}}""");
        web.Post($"{Azure}/_apis/wit/wiql?", """{"workItems":[{"id":7},{"id":6}]}""");
        web.Get($"{Azure}/_apis/wit/workitems?ids=7,6&", $"{{\"value\":[{Bug},{Story}]}}");
        web.Get($"{Azure}/_apis/wit/workitems/7?", Bug);
    }

    private static RepositoryAction Move(string id, ProjectColumn? from, ProjectColumn to) => new(RepositoryActionKind.MoveItem) { Id = id, From = from, To = to };

    private static RepositoryAction Assign(string id) => new(RepositoryActionKind.AssignToMe) { Id = id };

    private Task<RepositoryResult<RepositoryDone>> RunAsync(RepositoryControl control, ProjectAddress project, RepositoryAction action)
    {
        var isOn = new RepositoryControlSwitch();
        isOn.TurnOn(project.Repository);
        return control.RunAsync(isOn, project.Repository, action, (plan, _) =>
        {
            _asked.Add(plan);
            return Task.FromResult(true);
        });
    }
}
