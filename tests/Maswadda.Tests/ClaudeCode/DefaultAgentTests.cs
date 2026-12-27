using Maswadda.App.ClaudeCode;
using Maswadda.App.Elements;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>Which agent "Send to Agent" starts with: the pad's own, else the one from Settings, else claude.</summary>
[Trait("Category", "Presentation")]
public sealed class DefaultAgentTests
{
    [Theory]
    [InlineData(null, null, "claude")]
    [InlineData(null, "agy", "agy")]
    [InlineData("codex", "agy", "codex")]
    [InlineData("codex", null, "codex")]
    [InlineData("claude", "agy", "claude")]
    [InlineData(" ", " Agy.exe ", "agy")]
    [InlineData("agy & dir", "codex", "codex")] // a damaged saved name never reaches the terminal
    [InlineData("agy & dir", "-x", "claude")]
    public void Order_IsPad_ThenSettings_ThenClaude(string? pad, string? settings, string expected) => Assert.Equal(expected, CliAgent.For(pad, settings));

    [Fact]
    public async Task SettingsRow_SavesOnlyACommandName_AndSaysWhyNot()
    {
        AppSettings saved = AppSettings.Default;
        var descriptor = (TextSettingDescriptor)SettingsCatalog.Find(nameof(AppSettings.DefaultAgentCommand))!;
        foreach (string word in new[] { "agent", "claude", "agy", "codex", "terminal" })
        {
            Assert.True(descriptor.Matches(word));
        }

        var row = (TextSettingRow)SettingRowFactory.CreateValueRow<AppSettings>(descriptor, () => saved, change =>
        {
            saved = change(saved);
            return Task.CompletedTask;
        })!;
        Assert.Equal(("claude", string.Empty), (row.Placeholder, row.Text));

        row.Text = " Agy.exe ";
        Assert.True(await row.CommitAsync());
        row.Refresh();
        Assert.Equal(("agy", "agy", null), (saved.DefaultAgentCommand, row.Text, row.Error));

        row.Text = "agy --yolo";
        Assert.False(await row.CommitAsync());
        Assert.Equal((CliAgent.NameProblem, "agy --yolo", "agy"), (row.Error, row.Text, saved.DefaultAgentCommand));
        row.Text = "agy --yol";
        Assert.Null(row.Error);
        row.RevertCommand.Execute(null);
        Assert.Equal("agy", row.Text);
        Assert.Equal("agy", descriptor.Set(saved, "a b").DefaultAgentCommand);

        row.Text = "  ";
        Assert.True(await row.CommitAsync());
        Assert.Null(saved.DefaultAgentCommand);
    }

    [Fact]
    public async Task PadBox_OverridesSettings_IsSavedWithThatPad_SurvivesARestart_AndEmptyGoesBack()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Work"), other = await h.CreatePadAsync("Other");
        await h.Settings.SaveAsync(h.Settings.Current with { DefaultAgentCommand = "agy" });
        await h.Main.InitializeAsync();
        await h.Main.ShowPadAsync(pad.Id);
        PadAgentViewModel agent = h.Main.PadAgent;
        agent.Refresh();
        Assert.Equal((string.Empty, "agy, from Settings"), (agent.Box.Text, agent.Hint));

        agent.Box.Text = "codex;dir";
        Assert.False(await agent.Box.CommitAsync());
        Assert.Equal(CliAgent.NameProblem, agent.Box.Error);
        Assert.Null((await h.ReloadAsync(pad.Id)).AgentCommand);

        agent.Box.Text = " Codex.CMD ";
        Assert.True(await agent.Box.CommitAsync());
        Assert.Equal(("codex", "codex"), (agent.Box.Text, h.Board.AgentCommand));
        await h.Workspace.RenameBoardAsync(pad.Id, "Renamed"); // other edits keep it
        await h.Workspace.SetProjectFolderAsync(pad.Id, @"C:\x");
        Board saved = await h.ReloadAsync(pad.Id);
        Assert.Equal(("codex", "Renamed", @"C:\x"), (saved.AgentCommand, saved.Title, saved.ProjectFolder));

        MainViewModel restarted = h.CreateAnotherMainViewModel();
        await restarted.InitializeAsync();
        await restarted.ShowPadAsync(pad.Id);
        Assert.Equal(("codex", "codex"), (restarted.Board.AgentCommand, restarted.PadAgent.Box.Text));

        // Another pad has none, and does not take text left in the box.
        agent.Box.Text = "left";
        await h.Main.ShowPadAsync(other.Id);
        Assert.Equal((null, string.Empty), (h.Board.AgentCommand, agent.Box.Text));
        await h.Main.ShowPadAsync(pad.Id);
        Assert.Equal("codex", agent.Box.Text);

        agent.Box.Text = string.Empty;
        Assert.True(await agent.Box.CommitAsync());
        Assert.Null((await h.ReloadAsync(pad.Id)).AgentCommand);
        await h.Settings.SaveAsync(h.Settings.Current with { DefaultAgentCommand = null });
        agent.Refresh();
        Assert.Equal("claude, the default", agent.Hint);
    }

    [Fact]
    public async Task Migration329_AddsTheColumnToAVersion328Database_AndKeepsItsPads()
    {
        using var root = new TempFolder("MswPadAgent");
        Board pad = Board.Create("Old pad", "text", DateTimeOffset.UtcNow, canvasBackgroundStyle: "Lined");
        pad.SetProjectFolder(@"C:\work", DateTimeOffset.UtcNow);
        string database;
        await using (ServiceProvider first = Services(root.Path))
        {
            await first.InitializeMaswaddaStorageAsync();
            database = first.GetRequiredService<MaswaddaStorageOptions>().DatabasePath;
            await first.GetRequiredService<IBoardRepository>().SaveAsync(pad);
        }

        const string Columns = "SELECT COUNT(*) FROM pragma_table_info('boards') WHERE name = 'agent_command';";
        await ExecuteAsync(database, "ALTER TABLE boards DROP COLUMN agent_command; DELETE FROM schema_migrations WHERE version = 329;");
        Assert.Equal(0L, await ExecuteAsync(database, Columns));
        for (int start = 0; start < 3; start++)
        {
            await using ServiceProvider services = Services(root.Path);
            await services.InitializeMaswaddaStorageAsync();
            var boards = services.GetRequiredService<IBoardRepository>();
            Board old = (await boards.GetByIdAsync(pad.Id))!;
            Assert.Equal(("Old pad", "text", "Lined", @"C:\work"), (old.Title, old.Description, old.CanvasBackgroundStyle, old.ProjectFolder));
            Assert.Equal(start == 0 ? null : "agy", old.AgentCommand);
            await boards.SetAgentCommandAsync(pad.Id, "agy", DateTimeOffset.UtcNow);
            if (start == 1)
            {
                await ExecuteAsync(database, "DELETE FROM schema_migrations WHERE version = 329;"); // stopped between the column and the note of it
            }
        }

        Assert.Equal(1L, await ExecuteAsync(database, Columns));
        Assert.Equal(1L, await ExecuteAsync(database, "SELECT COUNT(*) FROM schema_migrations WHERE version = 329;"));
    }

    [Fact]
    public async Task TheMenus_PromiseNoCertainAgent()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(pad => CanvasItem.Create(
            pad, CanvasItemType.TaskList, "Tasks", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, DateTimeOffset.UtcNow, "[ ] one"));
        harness.Board.CardActionProviders.Add(new SendToClaudeCodeActions(_ => { }));
        var list = (TaskListElementViewModel)harness.Board.Items.Single();
        string?[] tips =
        [
            list.GetActions(harness.Board.CreateActionContext()).Single(a => a.Id == SendToClaudeCodeActions.ActionId).ToolTip,
            new SendTaskToClaudeCodeActions((_, _, _) => { }).GetRowActions(list, list.Rows[0]).Single().ToolTip
        ];
        Assert.All(tips, t => Assert.Contains("an AI agent (Claude Code, agy, codex…)", t!, StringComparison.Ordinal));
    }

    private static ServiceProvider Services(string data)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = data });
        return services.BuildServiceProvider();
    }

    private static async Task<object?> ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
