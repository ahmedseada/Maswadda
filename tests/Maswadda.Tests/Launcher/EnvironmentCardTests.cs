using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Xunit;
using static Maswadda.Tests.Launcher.EnvironmentTestKit;

namespace Maswadda.Tests.Launcher;

/// <summary>The Environment card: what it adds, shows, saves and starts.</summary>
public sealed class EnvironmentCardTests
{
    [Fact]
    public async Task Adding_ByBrowseDropOrPaste_StartsNothing_AndAddsNothingTwice()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        EnvironmentElementViewModel card = kit.Card;
        Assert.True(card.IsEmpty);
        Assert.Contains("Drop a folder", card.EmptyText, StringComparison.Ordinal);

        string api = kit.AddFolder("Api");
        kit.AddFile("Web/package.json", """{ "scripts": { "start": "vite --port 5199" } }""");
        await card.AddAsync([api]);
        kit.Clipboard.NextPayload = new ClipboardPayload(ClipboardPayloadKind.Text, Text: $"\"{Path.Combine(Path.GetDirectoryName(api)!, "Web")}\"\r\nhttps://example.com/admin\r\n");
        Assert.True(await card.PasteAsync());
        Assert.Equal([("Api", ""), ("Web", ":5199"), ("example.com", "")], card.Rows.Select(r => (r.Name, r.PortText)));
        Assert.Equal([false, true, true], card.Rows.Select(r => r.IsNew));
        await WaitAsync(() => card.CountText == "0 of 2 ready"); // nobody watches a web page
        await WaitAsync(() => card.Rows[0].Hint == "Add a start command."); // once the disk was looked at

        kit.Clipboard.NextPayload = new ClipboardPayload(ClipboardPayloadKind.Files, FilePaths: [api]);
        Assert.True(await card.PasteAsync());
        Assert.Equal((3, "Already here: Api"), (card.Rows.Count, card.Notice));
        Assert.Empty(kit.Processes.Started);
    }

    [Fact]
    public async Task APaste_ForThePad_StaysWithThePad()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        string folder = kit.AddFolder("Api");
        foreach (ClipboardPayload other in new ClipboardPayload[]
                 {
                     new(ClipboardPayloadKind.Text, Text: "a plain note"), new(ClipboardPayloadKind.Text, Text: $"{folder}\nand words"),
                     new(ClipboardPayloadKind.Text, Text: @"Z:\not\there"), new(ClipboardPayloadKind.ImagePng), new(ClipboardPayloadKind.Empty)
                 })
        {
            kit.Clipboard.NextPayload = other;
            Assert.False(await kit.Card.PasteAsync());
        }

        // Copied cards whose text is a path.
        kit.Clipboard.SetCards(new ClipboardCards(kit.Card.BoardId, [kit.Card.Id]), folder);
        Assert.False(await kit.Card.PasteAsync());
        Assert.Empty(kit.Card.Rows);
    }

    [Fact]
    public async Task SeveralProjects_AndAScript_AskOnTheCard()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        EnvironmentElementViewModel card = kit.Card;
        kit.AddFile("shop/a/package.json", """{ "scripts": { "start": "x" } }""");
        kit.AddFile("shop/b/package.json", """{ "scripts": { "start": "x" } }""");
        string script = kit.AddFile("start_env.cmd", "start \"Vault\" cmd /k \"cd vault && start.cmd\"\r\nstart \"Queue\" cmd /k \"queue.cmd\"");
        await card.AddAsync([Path.Combine(Path.GetDirectoryName(script)!, "shop"), script]);
        Assert.Equal("shop has 2 projects that run.", card.Pick!.Title);
        card.Pick.Choices[0].IsChecked = false;
        await RunAsync(card.AddPickedCommand);
        Assert.Equal("Add the 2 services in this file", card.Pick!.AddText);
        await RunAsync(card.AddPickedCommand);
        Assert.Null(card.Pick);
        Assert.Equal(["b", "Vault", "Queue"], card.Rows.Select(r => r.Name));

        await card.AddAsync([script]);
        await RunAsync(card.AddFileCommand);
        Assert.Equal((script, 4), (card.Rows[^1].Path, card.Rows.Count));
        Assert.Empty(kit.Processes.Started);
    }

    [Fact]
    public async Task TheSetup_IsSavedAsItIsTyped_ARefusalGoesBack_AndASecretIsNeverShown()
    {
        const string Secret = "hunter2-correct-horse";
        await using EnvironmentTestKit kit = await CreateAsync();
        kit.AddFile("Api/start.cmd");
        await kit.Card.AddAsync([kit.AddFolder("Api")]);
        EnvironmentServiceRow row = kit.Card.Rows[0];
        await WaitAsync(() => row.Hint == "Check the start command.");
        row.ToggleSetupCommand.Execute(null);
        Assert.True(row.IsExpanded);
        row.Name = "Orders API";
        await kit.Card.Saving;
        row.StartCommand = "dotnet run";
        await kit.Card.Saving;
        row.Port = "5000";
        await kit.Card.Saving;
        Assert.Equal((":5000", string.Empty, true), (row.PortText, row.Hint, row.IsExpanded));
        row.Path = " ";
        await kit.Card.Saving;
        Assert.Contains("needs a folder", row.Hint, StringComparison.Ordinal);
        Assert.EndsWith("Api", row.Path, StringComparison.Ordinal);

        row.AddVariableCommand.Execute(null);
        EnvironmentVariableRow variable = row.Variables[0];
        variable.Name = "KEY";
        await kit.Card.Saving;
        variable.Value = Secret;
        await kit.Card.Saving;
        variable.IsSecret = true;
        await kit.Card.Saving;
        Assert.Equal(string.Empty, variable.Value);
        LauncherVariable stored = kit.Catalog.Data.Apps[0].Variables[0];
        Assert.True(stored.IsSecret);
        Assert.DoesNotContain(Secret, stored.Stored, StringComparison.Ordinal);
        variable.IsSecret = false;
        await kit.Card.Saving;
        Assert.Equal((string.Empty, false), (kit.Catalog.Data.Apps[0].Variables[0].Stored, kit.Catalog.Data.Apps[0].Variables[0].IsSecret));
        Assert.Equal("Orders API", kit.Catalog.Data.Apps[0].Name);

        // The command of the type is not kept twice, and one click makes a command the type's.
        row.TypeChoices.First(t => t.Label == ".NET").Command!.Execute(null);
        await kit.Card.Saving;
        row.StartCommand = "dotnet watch";
        await kit.Card.Saving;
        row.UseForTypeCommand.Execute(null);
        await kit.Card.Saving;
        Assert.Equal((string.Empty, "dotnet watch"), (kit.Catalog.Data.Apps[0].StartCommand, row.StartCommand));
    }

    [Fact]
    public async Task StartStopRestart_ShowOnTheRow_AndACrashKeepsItsExitCode()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        EnvironmentElementViewModel card = kit.Card;
        await AddThreeAsync(kit);
        await RunAsync(card.StartAllCommand);
        await WaitAsync(() => card.CountText == "3 of 3 ready");
        Assert.Equal(["A", "B", "C"], kit.Processes.Started.Select(s => kit.Catalog.Data.App(s.AppId)!.Name));
        kit.Clock.UtcNow += TimeSpan.FromSeconds(3672);
        Assert.Equal(("ready", "1:01:12"), (card.Rows[0].StateText, card.Rows[0].TimeText));

        kit.Processes.Crash(card.Rows[1].RunId!.Value, 7);
        await WaitAsync(() => card.Rows[1].StateText == "crashed (exit 7)");
        Assert.Equal((true, string.Empty, "2 of 3 ready"), (card.Rows[1].CanStart, card.Rows[1].TimeText, card.CountText));
        Assert.Contains("exit code 7", card.Rows[1].LastRunText, StringComparison.Ordinal);

        await RunAsync(card.RestartAllCommand); // only what runs
        await WaitAsync(() => card.CountText == "2 of 3 ready");
        Assert.Equal(["A", "C"], kit.Processes.Started.Skip(3).Select(s => kit.Catalog.Data.App(s.AppId)!.Name));
        card.Rows[0].StartCommand = "other";
        await card.Saving;
        await WaitAsync(() => card.Rows[0].Hint == "Restart to apply your changes.");
        await RunAsync(card.StopAllCommand);
        await WaitAsync(() => !card.HasAlive);

        card.Rows[0].Port = "99999";
        await card.Saving;
        await RunAsync(card.Rows[0].StartCommandAction);
        Assert.Contains("not a port", card.Rows[0].Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Environments_AreChosenRenamedAndLeft_AndACopiedCardKeepsItsChoice()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        EnvironmentElementViewModel card = kit.Card;
        await AddThreeAsync(kit);
        LauncherEnvironment work = await kit.Catalog.SaveEnvironmentAsync(new LauncherEnvironment { Name = "Work", Apps = [new(kit.Row("C").App.Id), new(kit.Row("A").App.Id)] });
        ActionDescriptor choice = card.EnvironmentChoices.Single(c => c.Label == "Work");
        choice.Command!.Execute(null);
        await WaitAsync(() => card.EnvironmentName == "Work" && card.Rows.Count == 2);
        Assert.Equal(["C", "A"], card.Rows.Select(r => r.Name));

        await RunAsync(card.ReorderCommand, new DropRequest(card.Rows[1], card.Rows[0], DropPlacement.Before));
        Assert.Equal(["A", "C"], card.Rows.Select(r => r.Name));
        await RunAsync(card.Rows[0].MoveDownCommand);
        Assert.Equal(["C", "A"], card.Rows.Select(r => r.Name));

        card.EnvironmentChoices.Single(c => c.Id == "environment.choose").Command!.Execute(null);
        Assert.Equal([("A", true), ("B", false), ("C", true)], card.Rows.Select(r => (r.Name, r.IsChosen)));
        kit.Row("B").IsChosen = true;
        await card.Saving;
        kit.Row("C").IsChosen = false;
        await card.Saving;
        card.DoneChoosingCommand.Execute(null);
        Assert.Equal(["A", "B"], card.Rows.Select(r => r.Name));

        await RunAsync(card.StartAllCommand);
        Assert.Equal(2, kit.Processes.Started.Count);
        await RunAsync(kit.Row("B").RemoveCommand);
        Assert.Equal(("A", 3), (Assert.Single(card.Rows).Name, kit.Catalog.Data.Apps.Count));

        // A copy of the card on any pad has the same stored text. Nobody waited for the save of the choice above.
        await CardWrites.OneByOneAsync(kit.Harness.Items, () => Task.CompletedTask);
        CanvasItem stored = (await kit.Harness.Items.GetByIdAsync(card.Id))!;
        Assert.Equal(work.Id, EnvironmentElementCore.Load(stored.TextContent).Data.EnvironmentId);
        await kit.OpenAsync(EnvironmentElementCore.Load(stored.TextContent));
        Assert.Equal(("Work", "A"), (kit.Card.EnvironmentName, Assert.Single(kit.Card.Rows).Name));

        await kit.Catalog.DeleteEnvironmentAsync(work.Id);
        await WaitAsync(() => kit.Card is { EnvironmentName: "All services", Rows.Count: 3 });
    }

    [Fact]
    public async Task ServicesStayOutOfCopies_Search_Ai_AndMcp()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        await AddThreeAsync(kit);
        CanvasItem stored = (await kit.Harness.Items.GetByIdAsync(kit.Card.Id))!;
        Assert.Null(kit.Card.AiContextText);
        Assert.Equal(string.Empty, kit.Card.ToPlainText());
        Assert.Null(CardView.From(stored).Text);
        string everything = string.Join('\n', stored.TextContent, kit.Card.ToMarkdown(), kit.Card.SearchText, DefaultCardPlainTextProvider.Instance.GetPlainText(stored));
        Assert.DoesNotContain("run-a", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("MaswaddaEnvironment_", everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRowMenu_OffersOnlyWhatFits()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        await AddThreeAsync(kit);
        EnvironmentServiceRow row = kit.Row("A");
        Assert.DoesNotContain(row.BuildMenu(), m => m.Id is "service.port" or "service.remove" or "service.restart");
        row.Port = "5000";
        await kit.Card.Saving;
        Assert.Contains(row.BuildMenu(), m => m.Id == "service.port");
        await kit.Card.AddAsync(["https://example.com"]);
        Assert.DoesNotContain(kit.Row("example.com").BuildMenu(), m => m.Id is "service.ide" or "service.terminal" or "service.folder");

        await RunAsync(row.StartCommandAction);
        await RunAsync(row.DeleteCommand);
        Assert.Equal(("Stop it first.", 4), (row.Notice, kit.Card.Rows.Count));
        await RunAsync(row.StopCommand);
        await RunAsync(row.DeleteCommand);
        Assert.Equal((3, "Delete A?"), (kit.Card.Rows.Count, kit.Dialogs.Asked[^1].Title));
    }

    [Fact]
    public async Task Output_Filters_Follows_AndCopies()
    {
        await using EnvironmentTestKit kit = await CreateAsync();
        await AddThreeAsync(kit);
        kit.Processes.Output.AddRange(Enumerable.Range(1, 30_000).Select(i => $"line {i}"));
        Assert.False(kit.Card.Rows[0].CanShowOutput);
        await RunAsync(kit.Card.Rows[0].StartCommandAction);
        await WaitAsync(() => kit.Card.Rows[0].CanShowOutput);
        kit.Card.Rows[0].OutputCommand.Execute(null);
        EnvironmentOutput output = kit.Card.Output!;
        await WaitAsync(() => output.Lines.Count == EnvironmentOutput.MaxLines);
        Assert.Equal("line 30000", output.Lines[^1].Text);
        output.Filter = "LINE 2999";
        Assert.Equal(10, output.Lines.Count); // 29990 to 29999; 2999 itself is no longer kept
        output.CopyCommand.Execute(new List<object> { output.Lines[0] });
        Assert.Equal(output.Lines[0].Text, kit.Clipboard.LastSetText);
        output.ClearCommand.Execute(null);
        Assert.True(output.IsEmpty);
        kit.Card.CloseOutputCommand.Execute(null);
        Assert.Null(kit.Card.Output);
    }

    private static async Task AddThreeAsync(EnvironmentTestKit kit)
    {
        await kit.Catalog.AddAppsAsync([.. new[] { "A", "B", "C" }.Select(n => new LauncherApp { Name = n, Path = kit.AddFolder(n), StartCommand = $"run-{n.ToLowerInvariant()}" })], null);
        await WaitAsync(() => kit.Card.Rows.Count == 3);
    }
}
