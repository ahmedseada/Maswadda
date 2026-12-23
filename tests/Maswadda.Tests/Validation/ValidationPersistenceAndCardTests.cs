using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Validation;

[Trait("Category", "Infrastructure")]
public sealed class ValidationPersistenceTests : IDisposable
{
    private readonly TempFolder _data = new("MswValData");

    public void Dispose() => _data.Dispose();

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = _data.Path });
        services.AddSingleton<IValidationResultRepository, SqliteValidationResultRepository>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Badge_PersistsWithTheCard_RefreshesOnRerun_AndIsDeletedWithTheCard()
    {
        Guid itemId, boardId, resultCardId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var failing = new ValidationResult
        {
            Status = ValidationStatus.Failed,
            Ecosystem = ValidationEcosystem.DotNet,
            Target = @"C:\repo",
            Command = "dotnet test",
            Totals = new TestTotals(3, 2, 1, 0),
            Failures = [new TestFailure("T.Fails", "Expected 1", @"C:\repo\T.cs", 9)],
            StartedAt = now,
            Duration = TimeSpan.FromSeconds(4)
        };

        await using (ServiceProvider provider = CreateProvider())
        {
            await provider.InitializeMaswaddaStorageAsync();
            Board board = Board.Create("Pad", null, now);
            CanvasItem item = CanvasItem.Create(board.Id, CanvasItemType.FolderShortcut, "repo", CanvasRect.Create(0, 0, 200, 100), StorageMode.ExternalLinked, now, filePath: @"C:\repo");
            await provider.GetRequiredService<IBoardRepository>().SaveAsync(board);
            await provider.GetRequiredService<ICanvasItemRepository>().SaveAsync(item);
            (itemId, boardId) = (item.Id, board.Id);

            var repo = provider.GetRequiredService<IValidationResultRepository>();
            await repo.SaveAsync(new StoredValidationResult(itemId, boardId, failing, resultCardId));
        }

        // Fresh provider = app restart.
        await using (ServiceProvider provider = CreateProvider())
        {
            var repo = provider.GetRequiredService<IValidationResultRepository>();
            StoredValidationResult stored = Assert.Single(await repo.GetAllAsync());
            Assert.Equal(itemId, stored.ItemId);
            Assert.Equal(resultCardId, stored.ResultItemId);
            Assert.Equal(ValidationStatus.Failed, stored.Result.Status);
            Assert.Equal(9, stored.Result.Failures[0].Line);
            Assert.Equal("✖ 1 failing", $"{ValidationBadge.From(stored.Result).Glyph} {ValidationBadge.From(stored.Result).Text}");

            // Re-run replaces the badge.
            await repo.SaveAsync(stored with { Result = failing with { Status = ValidationStatus.Passed, Failures = [], Totals = new TestTotals(3, 3, 0, 0) } });
            StoredValidationResult? rerun = await repo.GetAsync(itemId);
            Assert.Equal(ValidationStatus.Passed, rerun!.Result.Status);
            Assert.Equal("3 passing", ValidationBadge.From(rerun.Result).Text);

            // Deleting the card deletes its badge (foreign key cascade).
            await provider.GetRequiredService<ICanvasItemRepository>().DeleteBatchAsync([itemId]);
            Assert.Empty(await repo.GetAllAsync());
        }
    }

    [Fact]
    public async Task FolderOverride_RoundTripsCaseInsensitively_AndResets()
    {
        await using ServiceProvider provider = CreateProvider();
        await provider.InitializeMaswaddaStorageAsync();
        var repo = provider.GetRequiredService<IValidationResultRepository>();

        await repo.SaveOverrideAsync(new ValidationOverride { FolderPath = @"C:\Repo\App\", Executable = "dotnet", Arguments = ["test", "--filter", "Fast"] });
        ValidationOverride? loaded = await repo.GetOverrideAsync(@"c:\repo\app");

        Assert.NotNull(loaded);
        Assert.Equal("dotnet", loaded!.Executable);
        Assert.Equal(new[] { "test", "--filter", "Fast" }, loaded.Arguments);

        await repo.DeleteOverrideAsync(@"C:\REPO\APP");
        Assert.Null(await repo.GetOverrideAsync(@"C:\Repo\App"));
    }
}

[Trait("Category", "Validation")]
public sealed class ValidationCardLogicTests
{
    [Fact]
    public void Scaffolder_WrapsCSharpMembers_KeepsTypesAndTopLevelPrograms()
    {
        SnippetProject members = SnippetProjectScaffolder.Create("C#", "using System.Text;\npublic int Add(int a, int b) => a + b;", "net10.0", out _)!;
        SnippetProject types = SnippetProjectScaffolder.Create("csharp", "public class Calc { }", "net10.0", out _)!;
        SnippetProject program = SnippetProjectScaffolder.Create("cs", "Console.WriteLine(\"hi\");", "net10.0", out _)!;

        Assert.Contains("public partial class Snippet", members.Files["Snippet.cs"]);
        Assert.StartsWith("using System.Text;", members.Files["Snippet.cs"]);
        Assert.Equal(2, members.LineOffset);
        Assert.Contains("<OutputType>Library</OutputType>", types.Files["Snippet.csproj"]);
        Assert.Equal("public class Calc { }", types.Files["Snippet.cs"]);
        Assert.Contains("<OutputType>Exe</OutputType>", program.Files["Snippet.csproj"]);
        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", program.Files["Snippet.csproj"]);
    }

    [Fact]
    public void Scaffolder_OtherLanguages()
    {
        SnippetProject py = SnippetProjectScaffolder.Create("python", "def test_x():\n    assert True", null, out _)!;
        SnippetProject go = SnippetProjectScaffolder.Create("go", "func Add(a, b int) int { return a + b }", null, out _)!;
        SnippetProject rust = SnippetProjectScaffolder.Create("rust", "fn main() {}", null, out _)!;
        SnippetProject js = SnippetProjectScaffolder.Create("js", "import test from 'node:test';\ntest('x', () => {});", null, out _)!;

        Assert.True(py.Files.ContainsKey("test_snippet.py"));
        Assert.True(py.Detection.HasTests);
        Assert.StartsWith("package snippet", go.Files["snippet.go"]);
        Assert.Equal(2, go.LineOffset);
        Assert.True(rust.Files.ContainsKey("src/main.rs"));
        Assert.True(js.Files.ContainsKey("snippet.test.mjs"));
        Assert.Equal("node-test", js.Detection.TestRunnerHint);

        Assert.Null(SnippetProjectScaffolder.Create("typescript", "let x: number = 1", null, out string? tsProblem));
        Assert.Contains("FolderShortcut", tsProblem);
        Assert.Null(SnippetProjectScaffolder.Create("sql", "select 1", null, out string? sqlProblem));
        Assert.Contains("Supported", sqlProblem);
        Assert.Null(SnippetProjectScaffolder.Create("csharp", "   ", null, out string? emptyProblem));
        Assert.Contains("empty", emptyProblem);
    }

    [Fact]
    public void TargetResolver_FolderCard_LinkedCodeCard_Snippet()
    {
        using var folder = new TempFolder();
        folder.Write("src/Calc.cs", "class Calc {}");
        var options = new ValidationRunOptions();

        ValidationRequest? folderCard = ValidationTargetResolver.Resolve(
            new CardValidationInfo(Guid.NewGuid(), CanvasItemType.FolderShortcut, "repo", null, null, folder.Path), [], options, true, out _);
        ValidationRequest? linked = ValidationTargetResolver.Resolve(
            new CardValidationInfo(Guid.NewGuid(), CanvasItemType.Code, "src/Calc.cs", "class Calc { int X; }", "csharp", null), [folder.Path], options, false, out _);
        ValidationRequest? snippet = ValidationTargetResolver.Resolve(
            new CardValidationInfo(Guid.NewGuid(), CanvasItemType.Code, "Snippet", "x = 1", "python", null), [], options, true, out _);
        ValidationRequest? text = ValidationTargetResolver.Resolve(
            new CardValidationInfo(Guid.NewGuid(), CanvasItemType.Text, "Note", "x", null, null), [], options, true, out string? problem);

        Assert.Equal(folder.Path, folderCard!.FolderPath);
        Assert.True(folderCard.IncludeUncommittedChanges);
        Assert.Equal(folder.Path, linked!.FolderPath);
        Assert.False(linked.IncludeUncommittedChanges);
        WorkspaceOverlayFile overlay = Assert.Single(linked.Overlays);
        Assert.Equal(Path.Combine("src", "Calc.cs"), overlay.RelativePath);
        Assert.True(snippet!.IsSnippet);
        Assert.Equal("python", snippet.SnippetLanguage);
        Assert.Null(text);
        Assert.NotNull(problem);
        Assert.Null(ValidationTargetResolver.TargetFileFor(@"..\outside.cs", folder.Path));
        Assert.Null(ValidationTargetResolver.TargetFileFor("missing.cs", folder.Path));
    }

    [Fact]
    public void Formatter_And_Badges()
    {
        var failed = new ValidationResult
        {
            Status = ValidationStatus.Failed,
            Target = @"C:\repo",
            Command = "dotnet test",
            Totals = new TestTotals(5, 3, 2, 0),
            Failures = [new TestFailure("A.B", "boom\nmore", @"C:\repo\src\A.cs", 12), new TestFailure("C.D", "bad", null, 3)],
            StartedAt = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero),
            Duration = TimeSpan.FromSeconds(12.4)
        };

        string md = ValidationReportFormatter.ToMarkdown(failed, "Calc");

        Assert.StartsWith("## ✖ 2 failing · 3 passing", md);
        Assert.Contains("- **A.B**: boom", md);
        Assert.Contains("`src/A.cs:12`", md);
        Assert.Contains("`line 3`", md);
        Assert.Contains("12.4 s", md);

        Assert.Equal("⚠", ValidationBadge.From(ValidationResult.CouldNotRun("x", "dotnet not found", DateTimeOffset.Now)).Glyph);
        Assert.Equal("builds", ValidationBadge.From(new ValidationResult { Status = ValidationStatus.Passed, BuildOnly = true }).Text);
        Assert.Equal(ValidationBadgeTone.Running, ValidationBadge.Running("dotnet test").Tone);
    }
}
