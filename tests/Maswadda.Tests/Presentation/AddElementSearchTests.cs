using System.IO;
using System.Windows.Input;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>"Add an element" in Quick Open: the toolbar's search button, Ctrl+Shift+A or "+" typed first.</summary>
[Trait("Category", "Presentation")]
public sealed class AddElementSearchTests
{
    [Fact]
    public void TheButtonTheKeysAndThePlus_OpenTheList_WithEveryElementOnce() =>
        // With a UI thread, as in the app: the cards of the other pads arrive there while the list is in use.
        HiddenDesktop.Run(async () =>
        {
            await using PadWorkspaceHarness h = await StartAsync();
            QuickOpenViewModel quickOpen = h.Main.QuickOpen;

            h.Main.OpenAddElementCommand.Execute(null);
            await quickOpen.PendingSearch;
            Assert.True(quickOpen.IsOpen);
            Assert.True(quickOpen.IsAddMode);
            Assert.True(quickOpen.ShowPlaceholder);
            Assert.Equal("ADD AN ELEMENT", quickOpen.ModeBadge);
            Assert.Equal(ElementRegistry.Default.SearchEntries.Select(e => e.DisplayName), quickOpen.FilteredEntries.Select(e => e.Title));
            Assert.Equal(ElementRegistry.Default.SearchEntries.Select(e => e.Category.ToString()), quickOpen.FilteredEntries.Select(e => e.Group));
            Assert.All(quickOpen.FilteredEntries, e => Assert.NotNull(e.IconKey));
            quickOpen.Close();
            Assert.False(quickOpen.IsAddMode);

            Assert.True(h.Main.TryRunShortcut(Key.A, ModifierKeys.Control | ModifierKeys.Shift, isTyping: true, inCardEditor: true));
            Assert.True(quickOpen.IsAddMode);
            quickOpen.Close();

            h.Main.OpenQuickOpenCommand.Execute(null);
            Assert.False(quickOpen.IsAddMode);
            quickOpen.Query = "+";
            await quickOpen.PendingSearch;
            Assert.True(quickOpen.IsAddMode);
            Assert.Equal(ElementRegistry.Default.SearchEntries.Count, quickOpen.FilteredEntries.Count);
            quickOpen.Query = "";
            await quickOpen.PendingSearch;
            Assert.False(quickOpen.IsAddMode);
            Assert.DoesNotContain(quickOpen.FilteredEntries, e => e.Kind == QuickOpenKind.AddElement);
        });

    [Fact]
    public async Task EveryElementOfTheToolbar_IsFoundFirst_ByItsName()
    {
        QuickOpenViewModel quickOpen = Open();
        foreach (ElementDefinition element in ElementRegistry.Default.SliderEntries)
        {
            Assert.Equal(element.DisplayName, await FirstAsync(quickOpen, element.DisplayName));
        }
    }

    /// <summary>The names of the elements that became modes of one: each finds it once, and the card starts in that mode.</summary>
    [Theory]
    [InlineData("list", CanvasItemType.BulletList)]
    [InlineData("bullets", CanvasItemType.BulletList)]
    [InlineData("قائمة", CanvasItemType.BulletList)]
    [InlineData("todo", CanvasItemType.TaskList)]
    [InlineData("task list", CanvasItemType.TaskList)]
    [InlineData("new task", CanvasItemType.TaskList)]
    [InlineData("مهام", CanvasItemType.TaskList)]
    [InlineData("tree", CanvasItemType.TreeView)]
    [InlineData("outline", CanvasItemType.TreeView)]
    [InlineData("شجرة", CanvasItemType.TreeView)]
    [InlineData("time", CanvasItemType.Timer)]
    [InlineData("pomodoro", CanvasItemType.Timer)]
    [InlineData("وقت", CanvasItemType.Timer)]
    [InlineData("alarm", CanvasItemType.Reminder)]
    [InlineData("منبه", CanvasItemType.Reminder)]
    [InlineData("month", CanvasItemType.Calendar)]
    [InlineData("تقويم", CanvasItemType.Calendar)]
    [InlineData("agenda", CanvasItemType.Agenda)]
    public async Task OldNames_FindTheElementOnce_InTheirMode(string typed, CanvasItemType mode)
    {
        QuickOpenViewModel quickOpen = Open();
        await FirstAsync(quickOpen, typed);
        Assert.Equal(mode, ((ElementDefinition)quickOpen.FilteredEntries[0].Target!).Type);
        Assert.Single(quickOpen.FilteredEntries, e => ((ElementDefinition)e.Target!).Modes.Contains(mode));
    }

    [Theory]
    [InlineData("photo", "Image")]
    [InlineData("todo", "Task List")]
    [InlineData("checklist", "Task List")]
    [InlineData("http", "API Request")]
    [InlineData("sql", "Database")]
    [InlineData("equation", "LaTeX")]
    [InlineData("صورة", "Image")]
    [InlineData("صوره", "Image")] // as many people type it
    [InlineData("مهمة", "Task List")]
    [InlineData("ملاحظة", "Note")]
    [InlineData("جدول", "Table")]
    [InlineData("كود", "Code")]
    [InlineData("markdown", "Markdown")]
    [InlineData("md", "Markdown")]
    [InlineData("ماركداون", "Markdown")]
    [InlineData("new code", "Code")]
    [InlineData("link", "Web Link")]
    [InlineData("remindr", "Reminder")] // a typing mistake
    [InlineData("assumption", "Assumptions")]
    [InlineData("افتراض", "Assumptions")]
    [InlineData("steps", "Steps")]
    [InlineData("خطوات", "Steps")]
    [InlineData("phases", "Phases")]
    [InlineData("stages", "Phases")]
    [InlineData("milestones", "Phases")]
    [InlineData("مراحل", "Phases")]
    [InlineData("مرحلة", "Phases")]
    [InlineData("deploy", "Deploy")]
    [InlineData("iis", "Deploy")]
    [InlineData("نشر", "Deploy")]
    [InlineData("panel", "Panel")]
    [InlineData("container", "Panel")]
    [InlineData("إطار", "Panel")]
    [InlineData("process", "Process")] // a mode of Steps, and the card starts in it
    [InlineData("workflow", "Process")]
    [InlineData("عملية", "Process")]
    [InlineData("stepper", "Stepper")]
    [InlineData("wizard", "Stepper")]
    [InlineData("معالج", "Stepper")]
    [InlineData("wcag", "Color Palette")] // only in the description
    public async Task OtherWords_FindTheElement(string typed, string expected) => Assert.Equal(expected, await FirstAsync(Open(), typed));

    [Fact]
    public async Task BestMatchFirst_NameStart_ThenWordStart_ThenTheRest_AndTheGroupIsSearched()
    {
        QuickOpenViewModel quickOpen = Open();
        quickOpen.Query = "+co";
        await quickOpen.PendingSearch;
        List<string> found = quickOpen.FilteredEntries.Select(e => e.Title).ToList();
        Assert.Equal(["Code", "Color Palette", "Command", "Contact", "Counter"], found.Take(5).Order());
        Assert.True(found.IndexOf("Counter") < found.IndexOf("QR Code"));
        Assert.DoesNotContain("Secret", found); // "copying" in its description: two letters are not looked for there
        Assert.Equal("Co", quickOpen.FilteredEntries[0].TitleParts.Match);

        quickOpen.Query = "+media";
        await quickOpen.PendingSearch;
        Assert.Contains(quickOpen.FilteredEntries, e => e.Title == "Video");

        quickOpen.Query = "+zzqxv";
        await quickOpen.PendingSearch;
        Assert.True(quickOpen.IsEmptyResult);
        Assert.Contains("zzqxv", quickOpen.EmptyStateText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enter_AddsTheElementAsTheToolbarDoes_AndItIsFirstNextTime()
    {
        await using PadWorkspaceHarness h = await StartAsync();
        h.Main.OpenAddElementCommand.Execute(null);
        h.Main.QuickOpen.Query = "+checklist";
        await RunSelectedAsync(h);

        CanvasItemViewModel card = Assert.Single(h.Board.Items);
        Assert.Equal(CanvasItemType.TaskList, card.ItemType);
        Assert.Same(card, h.Board.PrimarySelectedItem);
        Assert.False(h.Main.QuickOpen.IsOpen);

        h.Main.OpenAddElementCommand.Execute(null);
        QuickOpenEntry first = h.Main.QuickOpen.FilteredEntries[0];
        Assert.Equal(("Task List", QuickOpenViewModel.RecentElementsGroup), (first.Title, first.Group));
        Assert.Single(h.Main.QuickOpen.FilteredEntries, e => e.Title == "Task List");
    }

    [Fact]
    public async Task AFileElement_IsPlacedEmpty_AndThenAsks()
    {
        await using PadWorkspaceHarness h = await StartAsync();
        string file = Path.Combine(Path.GetTempPath(), $"maswadda-{Guid.NewGuid():N}.mp3");
        await File.WriteAllBytesAsync(file, [1, 2, 3]);
        try
        {
            string? filter = null;
            h.Main.AskForFile = (_, f) => { filter = f; return null; };
            h.Main.OpenAddElementCommand.Execute(null);
            h.Main.QuickOpen.Query = "+music";
            await RunSelectedAsync(h);
            Assert.Null(filter);
            CanvasItemViewModel card = Assert.Single(h.Board.Items);
            await ((AsyncRelayCommand)card.ChooseCommand).ExecuteAsync(null);
            Assert.Contains("*.mp3", filter, StringComparison.Ordinal);
            Assert.True(card.AsksForTarget);

            h.Main.AskForFile = (_, _) => file;
            await ((AsyncRelayCommand)card.ChooseCommand).ExecuteAsync(null);
            Assert.Equal((CanvasItemType.Audio, true), (Assert.Single(h.Board.Items).ItemType, h.Board.Items[0].HasFileOnDisk));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void NormalSearch_ShowsTheElementOnce_AndTheCommandsAndVoiceKeepTheirEntries() =>
        // With a UI thread, as in the app: the cards of the other pads arrive there while the list is in use.
        HiddenDesktop.Run(async () =>
        {
            await using PadWorkspaceHarness h = await StartAsync();
            QuickOpenViewModel quickOpen = h.Main.QuickOpen;
            h.Main.OpenQuickOpenCommand.Execute(null);
            await AskPadsPanelTests.UntilAsync(() => !quickOpen.IsLoadingCards);

            quickOpen.Query = "note";
            await quickOpen.PendingSearch;
            QuickOpenEntry note = Assert.Single(quickOpen.FilteredEntries, e => e.ShortcutHint == "Ctrl+N");
            Assert.Equal((QuickOpenKind.AddElement, QuickOpenViewModel.AddElementGroup), (note.Kind, note.Group));

            quickOpen.Query = "code";
            await quickOpen.PendingSearch;
            Assert.Contains(quickOpen.FilteredEntries, e => e.Kind == QuickOpenKind.AddElement && e.Title == "Code");
            Assert.DoesNotContain(quickOpen.FilteredEntries, e => e.Title == "New Code");

            quickOpen.Query = ">new code";
            await quickOpen.PendingSearch;
            Assert.Contains(quickOpen.FilteredEntries, e => e.Title == "New Code");
            Assert.DoesNotContain(quickOpen.FilteredEntries, e => e.Kind == QuickOpenKind.AddElement);
            Assert.Contains(h.Main.BuildCommandEntries(), e => e.Title == "New Code"); // what voice commands match
        });

    [Fact]
    public async Task WithNoPadOpen_ItSaysSo()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Assert.False(h.Board.HasActiveBoard);
        h.Main.OpenAddElementCommand.Execute(null);
        h.Main.QuickOpen.Query = "+table";
        await RunSelectedAsync(h);

        Assert.Contains(h.Main.Notifications.Notifications, n => n.Title == "No pad is open" && n.Message.Contains("Table", StringComparison.Ordinal));
    }

    private static async Task<PadWorkspaceHarness> StartAsync()
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        Board pad = await h.CreatePadAsync("Pad");
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        return h;
    }

    private static async Task RunSelectedAsync(PadWorkspaceHarness h)
    {
        h.Main.QuickOpen.ExecuteSelectedCommand.Execute(null);
        await h.Main.QuickOpen.PendingSearch;
        for (int i = 0; i < 500 && !h.Main.CreateElementCommand.CanExecute(ElementRegistry.Default.SliderEntries[0]); i++)
        {
            await Task.Delay(10);
        }
    }

    /// <summary>Quick Open on the real elements with the app's matcher (Arabic, typing mistakes).</summary>
    private static QuickOpenViewModel Open()
    {
        var notifications = new NotificationCenterViewModel(new SynchronousUiDeliveryBus(), new FakeClipboardPort(), new FakeDateTimeProvider(),
            new InMemorySettingsService(), NullLogger<NotificationCenterViewModel>.Instance);
        var quickOpen = new QuickOpenViewModel(notifications, matcher: new IdrakTextSearchService(NullLogger<IdrakTextSearchService>.Instance));
        quickOpen.Open(new QuickOpenCatalog { Elements = ElementRegistry.Default.SearchEntries }, initialQuery: QuickOpenViewModel.AddElementPrefix);
        return quickOpen;
    }

    private static async Task<string?> FirstAsync(QuickOpenViewModel quickOpen, string typed)
    {
        quickOpen.Query = QuickOpenViewModel.AddElementPrefix;
        quickOpen.Query = QuickOpenViewModel.AddElementPrefix + typed;
        await quickOpen.PendingSearch;
        return quickOpen.FilteredEntries.FirstOrDefault()?.Title;
    }
}
