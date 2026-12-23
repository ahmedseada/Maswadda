using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Validation;
using Maswadda.App.ViewModels;
using Maswadda.Application.Validation;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Validation;

/// <summary>
/// Agent L's validation feature on the element framework: the badge lives once in ElementChrome's header (so every
/// element gets it), the "Test results" view is part of the Code body template, and "Run Tests in Sandbox" is one
/// shared action contributed by the elements that can be validated.
/// </summary>
[Collection(ValidationStoreCollection.Name)]
public sealed class ValidationChromeTests : IDisposable
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace ValidationNs = "clr-namespace:Maswadda.App.Validation";

    private readonly ValidationBadgeStore? _previousStore = ValidationBadgeStore.Current;
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaValidationChrome_{Guid.NewGuid():N}");

    public ValidationChromeTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        ValidationBadgeStore.Current = _previousStore;
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void Badge_IsInTheChromeHeader_OnceForEveryElement_BoundToTheCardId()
    {
        XDocument chrome = XDocument.Load(RepoFile("src/Maswadda.App/Elements/ElementChrome.xaml"));
        XElement header = chrome.Descendants(Presentation + "Border")
            .Single(e => (string?)e.Attribute(Xaml + "Name") == "PART_HeaderHost");

        XElement badge = Assert.Single(header.Descendants(ValidationNs + "ValidationBadgeView"));
        Assert.Equal("{Binding Id}", (string?)badge.Attribute("ItemId"));
        Assert.Single(chrome.Descendants(ValidationNs + "ValidationBadgeView"));

        // No element template or the canvas draws its own badge any more (the old card template had one).
        foreach (string xaml in Directory.EnumerateFiles(RepoFile("src/Maswadda.App/Elements"), "*.xaml", SearchOption.AllDirectories)
            .Append(RepoFile("src/Maswadda.App/Controls/SpatialCanvasControl.xaml")))
        {
            if (!xaml.EndsWith("ElementChrome.xaml", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("ValidationBadgeView", File.ReadAllText(xaml));
            }
        }
    }

    [Fact]
    public void ResultView_IsPartOfTheCodeBodyTemplate_AndNotOfTheCanvas()
    {
        XDocument code = XDocument.Load(RepoFile("src/Maswadda.App/Elements/Code/CodeElement.xaml"));
        XElement body = code.Root!.Elements(Presentation + "DataTemplate")
            .Single(t => (string?)t.Attribute(Xaml + "Key") is null);
        XElement view = Assert.Single(body.Descendants(ValidationNs + "ValidationResultCardView"));
        Assert.Equal("{Binding IsEditing}", (string?)view.Attribute("IsSuppressed"));
        Assert.DoesNotContain("ValidationResultCardView", File.ReadAllText(RepoFile("src/Maswadda.App/Controls/SpatialCanvasControl.xaml")));
    }

    [Fact]
    public void BadgeStore_ShowsRunning_ThenTheResult_AndMapsTheResultCard()
    {
        var store = new ValidationBadgeStore();
        Guid card = Guid.NewGuid();
        Guid resultCard = Guid.NewGuid();
        var changed = new List<Guid>();
        store.Changed += changed.Add;

        Assert.Null(store.BadgeFor(card));
        store.SetRunning(card, "dotnet test");
        Assert.Equal(ValidationBadgeTone.Running, store.BadgeFor(card)!.Tone);

        store.ClearRunning(card);
        store.Set(new StoredValidationResult(card, Guid.NewGuid(), Failed(), resultCard));
        Assert.Equal("✖", store.BadgeFor(card)!.Glyph);
        Assert.Same(store.Get(card), store.GetByResultCard(resultCard));
        Assert.Contains(resultCard, changed);
    }

    [Theory]
    [InlineData(CanvasItemType.Code, true)]
    [InlineData(CanvasItemType.FolderShortcut, true)]
    [InlineData(CanvasItemType.Text, false)]
    [InlineData(CanvasItemType.Link, false)]
    public async Task RunTests_IsOneSharedAction_OnValidatableCardsOnly(CanvasItemType type, bool expected)
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        ValidationBadgeStore.Current = new ValidationBadgeStore();
        using CanvasItemViewModel vm = Create(type);
        var context = new ElementActionContext(harness.Board, IsAiEnabled: false, OpenPreviewOnDoubleClick: true);

        ActionDescriptor? popover = vm.GetActions(context, ActionPlacement.Popover).SingleOrDefault(a => a.Id == ValidationActions.RunTestsId);
        ActionDescriptor? menu = vm.GetActions(context, ActionPlacement.ContextMenu).SingleOrDefault(a => a.Id == ValidationActions.RunTestsId);
        Assert.Equal(expected, popover is not null);
        Assert.Equal(expected, menu is not null);
        if (!expected)
        {
            return;
        }

        Assert.Equal("Run Tests in Sandbox", menu!.Label);
        Assert.True(menu.IsEnabled);
        Assert.DoesNotContain(vm.GetActions(context), a => a.Id == ValidationActions.ShowResultsId);

        // While a run is in progress the action explains why it is disabled; after a run "Show Test Results" appears.
        ValidationBadgeStore.Current.SetRunning(vm.Id, "dotnet test");
        ActionDescriptor busy = vm.GetActions(context).Single(a => a.Id == ValidationActions.RunTestsId);
        Assert.False(busy.IsEnabled);
        Assert.Contains("in progress", busy.ToolTip);

        ValidationBadgeStore.Current.ClearRunning(vm.Id);
        ValidationBadgeStore.Current.Set(new StoredValidationResult(vm.Id, vm.BoardId, Failed(), null));
        Assert.Contains(vm.GetActions(context, ActionPlacement.ContextMenu), a => a.Id == ValidationActions.ShowResultsId);
    }

    private CanvasItemViewModel Create(CanvasItemType type)
    {
        var item = CanvasItem.Create(Guid.NewGuid(), type, type.ToString(), CanvasRect.Create(0, 0, 300, 200),
            type == CanvasItemType.FolderShortcut ? StorageMode.ExternalLinked : StorageMode.Inline, DateTimeOffset.UtcNow,
            textContent: type == CanvasItemType.FolderShortcut ? _tempRoot : "x",
            filePath: type == CanvasItemType.FolderShortcut ? _tempRoot : null);
        return ElementRegistry.Default.CreateViewModel(item, new ElementServices(
            new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault")), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance));
    }

    private static ValidationResult Failed() => new()
    {
        Status = ValidationStatus.Failed,
        Target = @"C:\repo",
        Command = "dotnet test",
        Totals = new TestTotals(2, 1, 1, 0),
        Failures = [new TestFailure("T.Fails", "Expected 1", @"C:\repo\T.cs", 9)],
        StartedAt = DateTimeOffset.UtcNow
    };

    /// <summary>A file of the repository, found from this test file's compile-time path (works with any output folder).</summary>
    internal static string RepoFile(string relative, [CallerFilePath] string thisFile = "")
    {
        DirectoryInfo? dir = new FileInfo(thisFile).Directory;
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Maswadda.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."), relative.Replace('/', Path.DirectorySeparatorChar));
    }
}

/// <summary>Tests that swap the process-wide <see cref="ValidationBadgeStore.Current"/> run one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ValidationStoreCollection
{
    public const string Name = "ValidationBadgeStore.Current";
}
