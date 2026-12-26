using System.Windows;
using System.Windows.Input;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Voice;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Element content (C2): the shared row editing of Bullets / Task List / Tree View, the bullet marker, tree fold
/// persistence, RTL persistence and the LTR guard, Arabic alignment, and G's ports on Text, Audio, Image and File.
/// </summary>
public sealed class ElementContentTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaContentTests_{Guid.NewGuid():N}");
    private readonly FakeVaultStorageService _vault;
    private readonly InlineUiDeliveryBus _bus = new();
    private readonly RecordingNotificationCenter _notifications = new();
    private readonly Guid _boardId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public ElementContentTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _vault = new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    // ------------------------------------------------------------------ row editing (shared by the three types)

    [Fact]
    public void Enter_SplitsTheRowAtTheCaret_AndBackspaceOnAnEmptyRowRemovesIt()
    {
        using BulletListElementViewModel list = Create<BulletListElementViewModel>(CanvasItemType.BulletList, "Alpha beta\nGamma");

        ListRowViewModel created = list.InsertRowAfter(list.Rows[0], caretIndex: 5);
        Assert.Equal(["Alpha", " beta", "Gamma"], list.Rows.Select(r => r.Text));
        Assert.Same(created, list.Rows[1]);

        ListRowViewModel empty = list.InsertRowAfter(list.Rows[2]);
        Assert.Equal(string.Empty, empty.Text);
        Assert.Equal(4, list.Rows.Count);

        ListRowViewModel? focus = list.RemoveRowKeepingChildren(empty);
        Assert.Equal(3, list.Rows.Count);
        Assert.Same(list.Rows[2], focus);
    }

    [Fact]
    public async Task TabAndShiftTab_IndentAndOutdent_AndNestingIsStoredTwoSpacesPerLevel()
    {
        using BulletListElementViewModel list = Create<BulletListElementViewModel>(CanvasItemType.BulletList, "Fruit\nApple\nPear\nVeg");

        Assert.False(list.IndentRow(list.Rows[0]));
        Assert.True(list.IndentRow(list.Rows[1]));
        Assert.True(list.IndentRow(list.Rows[2]));
        Assert.Equal([0, 1, 1, 0], list.Rows.Select(r => r.Depth));
        Assert.True(list.Rows[0].HasChildren);

        await list.CommitEditsAsync();
        Assert.Equal("Fruit\n  Apple\n  Pear\nVeg", list.TextContent);
        Assert.Equal("## Bullets\n\n- Fruit\n  - Apple\n  - Pear\n- Veg", list.ToMarkdown().Replace("\r\n", "\n", StringComparison.Ordinal));

        Assert.True(list.OutdentRow(list.Rows[1]));
        Assert.Equal([0, 0, 1, 0], list.Rows.Select(r => r.Depth));
        Assert.False(list.OutdentRow(list.Rows[0]));

        // Reload keeps the nesting.
        using BulletListElementViewModel reloaded = Create<BulletListElementViewModel>(CanvasItemType.BulletList, "Fruit\n  Apple\n  Pear\nVeg");
        Assert.Equal([0, 1, 1, 0], reloaded.Rows.Select(r => r.Depth));
        Assert.Equal(["•", "◦", "◦", "•"], reloaded.Rows.Select(r => r.DisplayMarker));
    }

    [Fact]
    public void BackspaceOnAParent_KeepsItsChildren_ByMovingThemUpOneLevel()
    {
        using TreeViewElementViewModel tree = Create<TreeViewElementViewModel>(CanvasItemType.TreeView, "Root\n  \n    Leaf");
        ListRowViewModel emptyParent = tree.Rows[1];
        Assert.Equal(string.Empty, emptyParent.Text);

        tree.RemoveRowKeepingChildren(emptyParent);

        Assert.Equal(["Root", "Leaf"], tree.Rows.Select(r => r.Text));
        Assert.Equal([0, 1], tree.Rows.Select(r => r.Depth));
    }

    [Fact]
    public void ContentsCard_MadeBeforeItsFeatureWasRemoved_StillOpensAndCanBeEdited()
    {
        using TreeViewElementViewModel contents = Create<TreeViewElementViewModel>(
            CanvasItemType.TreeView, "Quantum · Electron (2)\n  Physics 0\n  Physics 1\nالطبخ (1)\n  خبز");

        Assert.Equal(["Quantum · Electron (2)", "Physics 0", "Physics 1", "الطبخ (1)", "خبز"], contents.Rows.Select(r => r.Text));
        Assert.Equal([0, 1, 1, 0, 1], contents.Rows.Select(r => r.Depth));
        contents.RemoveRowKeepingChildren(contents.Rows[4]);
        Assert.Equal(4, contents.Rows.Count);
    }

    [Fact]
    public void AltArrowsAndDrag_MoveARowWithItsChildren_AndNeverIntoItself()
    {
        using TaskListElementViewModel tasks = Create<TaskListElementViewModel>(CanvasItemType.TaskList, "[ ] A\n  [ ] A1\n[x] B\n[ ] C");
        ListRowViewModel a = tasks.Rows[0];
        ListRowViewModel a1 = tasks.Rows[1];
        ListRowViewModel b = tasks.Rows[2];
        ListRowViewModel c = tasks.Rows[3];

        Assert.True(tasks.MoveRowDown(a));
        Assert.Equal([b, a, a1, c], tasks.Rows);
        Assert.True(tasks.MoveRowUp(a));
        Assert.Equal([a, a1, b, c], tasks.Rows);
        Assert.False(tasks.MoveRowUp(a));

        Assert.False(tasks.CanMoveRow(new DropRequest(a, a1, DropPlacement.After)));
        Assert.True(tasks.MoveRow(new DropRequest(c, a, DropPlacement.Before)));
        Assert.Equal([c, a, a1, b], tasks.Rows);

        Assert.True(tasks.MoveRow(new DropRequest(a, b, DropPlacement.After)));
        Assert.Equal([c, b, a, a1], tasks.Rows);
        Assert.Equal(1, a1.Depth);
    }

    [Fact]
    public async Task AddRow_OnABoard_AddsOneEmptyRow_ThatIsSavedOnceItHasAText()
    {
        (ElementContentBoard harness, _) = await ElementContentBoard.CreateWithPadAsync(
            _vault, _bus, _notifications, null,
            padId => [CanvasItem.Create(padId, CanvasItemType.BulletList, "List", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _now, textContent: "One\nTwo\nThree")]);
        BulletListElementViewModel list = Assert.IsType<BulletListElementViewModel>(harness.Board.Items.Single());

        await ((AsyncRelayCommand)list.AddRowCommand).ExecuteAsync(null);
        await ((AsyncRelayCommand)list.AddRowCommand).ExecuteAsync(null);
        Assert.Equal(4, list.Rows.Count);
        list.Rows[3].Text = "مهمة عربية جديدة";
        await ((AsyncRelayCommand)list.AddRowCommand).ExecuteAsync(null);
        await list.CommitEditsAsync();

        Assert.Equal(5, list.Rows.Count);
        CanvasItem? stored = await harness.Items.GetByIdAsync(list.Id);
        Assert.Equal("One\nTwo\nThree\nمهمة عربية جديدة", stored!.TextContent); // the empty row is only there to type in
    }

    [Fact]
    public void RowKeys_MapToTheSharedRowActions()
    {
        static ElementBehaviors.RowKeyAction Resolve(Key key, ModifierKeys modifiers = ModifierKeys.None, bool empty = false, bool atStart = false, bool first = true, bool last = true) =>
            ElementBehaviors.ResolveRowKey(key, modifiers, empty, atStart, hasSelection: false, first, last);

        Assert.Equal(ElementBehaviors.RowKeyAction.InsertRow, Resolve(Key.Enter));
        Assert.Equal(ElementBehaviors.RowKeyAction.ToggleChecked, Resolve(Key.Enter, ModifierKeys.Control));
        Assert.Equal(ElementBehaviors.RowKeyAction.RemoveEmptyRow, Resolve(Key.Back, empty: true, atStart: true));
        Assert.Equal(ElementBehaviors.RowKeyAction.Outdent, Resolve(Key.Back, atStart: true));
        Assert.Equal(ElementBehaviors.RowKeyAction.None, Resolve(Key.Back));
        Assert.Equal(ElementBehaviors.RowKeyAction.Indent, Resolve(Key.Tab));
        Assert.Equal(ElementBehaviors.RowKeyAction.Outdent, Resolve(Key.Tab, ModifierKeys.Shift));
        Assert.Equal(ElementBehaviors.RowKeyAction.MoveUp, Resolve(Key.Up, ModifierKeys.Alt));
        Assert.Equal(ElementBehaviors.RowKeyAction.MoveDown, Resolve(Key.Down, ModifierKeys.Alt));
        Assert.Equal(ElementBehaviors.RowKeyAction.FocusAbove, Resolve(Key.Up));
        Assert.Equal(ElementBehaviors.RowKeyAction.None, Resolve(Key.Up, first: false));
        Assert.Equal(ElementBehaviors.RowKeyAction.FocusBelow, Resolve(Key.Down));
    }

    // ------------------------------------------------------------------ bullet marker (D08)

    [Fact]
    public async Task Marker_SetsExactlyTheChosenStyle_FromOneMarkerAction()
    {
        using BulletListElementViewModel list = Create<BulletListElementViewModel>(CanvasItemType.BulletList, "One\nTwo\n  Two a");
        ElementActionContext context = Board().CreateActionContext();

        IReadOnlyList<ActionDescriptor> actions = list.GetActions(context);
        ActionDescriptor marker = actions.Single(a => a.Id == "bullets.marker");
        Assert.DoesNotContain(actions, a => a.Id == "bullets.marker.quick");
        Assert.True((marker.Placement & ActionPlacement.Popover) != 0);
        Assert.Equal(BulletListElementViewModel.MarkerStyles.Select(m => m.Value), marker.Children.Select(c => (string)c.CommandParameter!));

        await list.SetMarkerAsync("Square");
        Assert.Equal("Square", list.BulletMarkerStyle);
        Assert.Equal("Square", list.Model.BulletMarkerStyle);
        Assert.All(list.Rows, r => Assert.Equal("▪", r.DisplayMarker));

        await ((AsyncRelayCommand)list.SetMarkerCommand).ExecuteAsync("Numbered");
        Assert.Equal(["1.", "2.", "1."], list.Rows.Select(r => r.DisplayMarker));
        Assert.Contains(list.MarkerActions, a => a.IsChecked == true && (string)a.CommandParameter! == "Numbered");
    }

    // ------------------------------------------------------------------ tree (D12)

    [Fact]
    public async Task Tree_FoldStateAndEmptyNodes_SurviveSaveAndReload()
    {
        using TreeViewElementViewModel tree = Create<TreeViewElementViewModel>(CanvasItemType.TreeView, "Root\n  Docs\n    Spec\n  \n    Orphan?\nOther");
        Assert.Equal(6, tree.Nodes.Count);
        Assert.Equal(string.Empty, tree.Nodes[3].Text);
        Assert.True(tree.Nodes[3].HasChildren);

        await tree.EditAndSaveAsync(() => tree.ToggleFold(tree.Nodes[1]));
        Assert.False(tree.Nodes[2].IsVisible);
        Assert.Equal("Root\n  ▸ Docs\n    Spec\n  \n    Orphan?\nOther", tree.TextContent);

        using TreeViewElementViewModel reloaded = Create<TreeViewElementViewModel>(CanvasItemType.TreeView, tree.TextContent);
        Assert.Equal(["Root", "Docs", "Spec", "", "Orphan?", "Other"], reloaded.Nodes.Select(n => n.Text));
        Assert.False(reloaded.Nodes[1].IsExpanded);
        Assert.False(reloaded.Nodes[2].IsVisible);
        Assert.Equal(2, reloaded.Nodes[4].Depth);
        Assert.Equal("Root\n  Docs\n    Spec\n  \n    Orphan?\nOther", reloaded.ToPlainText());

        ListRowViewModel child = reloaded.AddTreeNode(reloaded.Nodes[0], "New child");
        Assert.Equal(1, child.Depth);
        Assert.Equal(5, reloaded.Nodes.IndexOf(child));
    }

    // ------------------------------------------------------------------ task list (D07 compatibility)

    [Fact]
    public void TaskList_NestedRows_AreCountedOnTheDashboard_AndTickingKeepsTheIndent()
    {
        using TaskListElementViewModel tasks = Create<TaskListElementViewModel>(CanvasItemType.TaskList, "[ ] Ship\n  [x] Tests\n  [ ] Docs");
        Assert.Equal("1/3 done", tasks.TaskListSummary);
        Assert.True(tasks.ToggleChecked(tasks.Rows[2]));
        Assert.Equal("2/3 done", tasks.TaskListSummary);

        string stored = "[ ] Ship\n  [x] Tests\n  [ ] Docs";
        CanvasItem card = Item(CanvasItemType.TaskList, "Release", stored);
        List<TaskEntry> entries = TaskDashboardService.CollectTasks(_boardId, [card]);
        Assert.Equal(3, entries.Count);
        Assert.Equal("Docs", entries[2].Text);

        Assert.Equal("[ ] Ship\n  [x] Tests\n  [x] Docs", TaskListText.SetRowDone(stored, 2, done: true));
    }

    // ------------------------------------------------------------------ RTL (D06, D09, D10, D11)

    [Fact]
    public void ListsReadRightToLeft_ForArabic_AndCodeRowsStayLeftToRight()
    {
        using BulletListElementViewModel list = Create<BulletListElementViewModel>(CanvasItemType.BulletList, "مهمة أولى\nمهمة ثانية\nif (x) { run(); }");
        Assert.Equal(FlowDirection.RightToLeft, list.Direction);
        Assert.True(list.SupportsDirection);
        Assert.False(list.Rows[0].IsCodeLike);
        Assert.True(list.Rows[2].IsCodeLike);
    }

    [Fact]
    public void ChosenDirection_IsStoredInCardMetadata_AndWinsOverDetectionOnReload()
    {
        using TextElementViewModel note = Create<TextElementViewModel>(CanvasItemType.Text, "Plain English note");
        Assert.Equal(FlowDirection.LeftToRight, note.Direction);
        Assert.False(note.HasChosenDirection);

        note.ToggleDirection();

        Assert.Equal(FlowDirection.RightToLeft, note.Direction);
        Assert.Equal(CardMetadata.RightToLeft, CardMetadata.Parse(note.Model.Metadata).Direction);

        using TextElementViewModel reloaded = Assert.IsType<TextElementViewModel>(TestElements.Create(note.Model, _vault, _bus, _notifications));
        Assert.Equal(FlowDirection.RightToLeft, reloaded.Direction);
        Assert.True(reloaded.HasChosenDirection);

        // An empty note created RTL reloads RTL (the D09 case).
        using TextElementViewModel empty = Create<TextElementViewModel>(CanvasItemType.Text, string.Empty);
        empty.Direction = FlowDirection.RightToLeft;
        using TextElementViewModel emptyReloaded = Assert.IsType<TextElementViewModel>(TestElements.Create(empty.Model, _vault, _bus, _notifications));
        Assert.Equal(FlowDirection.RightToLeft, emptyReloaded.Direction);
    }

    [Fact]
    public void CardMetadata_Direction_RoundTrips_AndNothingIsStoredWithoutAChoice()
    {
        Assert.Null(CardMetadata.Empty.ToJson());
        string json = (CardMetadata.Empty with { Direction = CardMetadata.LeftToRight }).ToJson()!;
        Assert.Equal(CardMetadata.LeftToRight, CardMetadata.Parse(json).Direction);
        Assert.Equal(CardMetadata.RightToLeft, CardMetadata.Parse("{\"direction\":\"rtl\",\"future\":1}").Direction);
        Assert.Contains("future", CardMetadata.Parse("{\"direction\":\"rtl\",\"future\":1}").ToJson());
    }

    [Fact]
    public void LtrGuard_SwitchesAnRtlNoteToLtr_WhenCodeIsTyped_OnceOnly()
    {
        using TextElementViewModel note = Create<TextElementViewModel>(CanvasItemType.Text, "ملاحظة عربية");
        Assert.Equal(FlowDirection.RightToLeft, note.Direction);

        note.TextContent = "ملاحظة عربية\nif (count > 0) {";

        Assert.Equal(FlowDirection.LeftToRight, note.Direction);
        Assert.Contains("Switched to left-to-right", _notifications.Published);
        Assert.Equal(CardMetadata.LeftToRight, CardMetadata.Parse(note.Model.Metadata).Direction);

        // The user switches back: more code does not flip it again (the guard fires on the change that brought code in).
        note.ToggleDirection();
        note.TextContent += "\n  return count;\n}";
        Assert.Equal(FlowDirection.RightToLeft, note.Direction);
    }

    [Fact]
    public void ArabicTypedIntoAnUnchosenNote_ReadsRightToLeftAtOnce()
    {
        using TextElementViewModel note = Create<TextElementViewModel>(CanvasItemType.Text, string.Empty);
        Assert.Equal(FlowDirection.LeftToRight, note.Direction);

        note.TextContent = "مرحبا بالعالم";

        Assert.Equal(FlowDirection.RightToLeft, note.Direction);
        Assert.False(note.HasChosenDirection);
    }

    [Theory]
    [InlineData("if (count > 0) {", true)]
    [InlineData("Console.WriteLine(\"hi\");", true)]
    [InlineData("const total = items.length;", true)]
    [InlineData("x => x * 2", true)]
    [InlineData("if you want to come", false)]
    [InlineData("انظر (المرجع) في الصفحة", false)]
    [InlineData("ملاحظة { مهمة }", false)]
    [InlineData("Buy milk and bread", false)]
    public void CodeLineDetection_IgnoresArabicProseAndPlainEnglish(string line, bool isCode) =>
        Assert.Equal(isCode, TextDirectionRules.IsCodeLine(line));

    [Fact]
    public void ArabicNotes_AlignOnScreenTerms_InRtl()
    {
        Assert.Equal(TextAlignment.Left, CanvasItemViewModel.RenderedAlignment(TextAlignment.Right, isRightToLeft: true));
        Assert.Equal(TextAlignment.Right, CanvasItemViewModel.RenderedAlignment(TextAlignment.Left, isRightToLeft: true));
        Assert.Equal(TextAlignment.Right, CanvasItemViewModel.RenderedAlignment(TextAlignment.Right, isRightToLeft: false));
        Assert.Equal(TextAlignment.Center, CanvasItemViewModel.RenderedAlignment(TextAlignment.Center, isRightToLeft: true));

        CanvasItem model = Item(CanvasItemType.Text, "Note", "ملاحظة عربية");
        model.SetTextAlignment(ItemTextAlignment.Right, _now);
        using TextElementViewModel note = Assert.IsType<TextElementViewModel>(TestElements.Create(model, _vault, _bus, _notifications));
        Assert.True(note.IsAlignRight);
        Assert.Equal(TextAlignment.Left, note.TextAlign);
    }

    // ------------------------------------------------------------------ Text: Clean text, Copy as image

    [Fact]
    public async Task CleanText_AppliesTheCleanersFixes_AndCopyAsImage_PutsTheShapedStickerOnTheClipboard()
    {
        var cleaner = new FakeTextCleaner();
        var sticker = new FakeTextSticker();
        var clipboard = new FakeClipboardPort();
        var tools = new ElementTools(clipboard: clipboard, textCleaner: cleaner, textSticker: sticker);
        using TextElementViewModel note = Create<TextElementViewModel>(CanvasItemType.Text, "مرحبا\u200B بالعالم", tools);

        ElementActionContext context = Board().CreateActionContext();
        Assert.True(note.GetActions(context).Single(a => a.Id == "text.clean").IsEnabled);

        await note.CleanTextAsync();
        Assert.Equal("مرحبا بالعالم", note.TextContent);
        Assert.Equal(TextElementViewModel.CleanOptions, cleaner.LastOptions);

        await note.CopyAsImageAsync();
        Assert.Equal(true, sticker.LastRequest?.RightToLeft);
        Assert.Equal("مرحبا بالعالم", sticker.LastRequest?.Text);
        Assert.NotNull(clipboard.LastSetImagePath);
        Assert.True(File.Exists(clipboard.LastSetImagePath));
        Assert.False(note.Job.IsRunning);
    }

    // ------------------------------------------------------------------ Audio: Enhance replaces Clean audio

    [Fact]
    public async Task AudioCard_ShowsTheDecodedWaveform_AndNoInventedBarsForAFormatIdrakCannotRead()
    {
        var codec = new IdrakPcmAudioCodec();
        string wav = Path.Combine(_tempRoot, "note.wav");
        File.WriteAllBytes(wav, codec.EncodeWav(new PcmAudio([.. Enumerable.Range(0, 8000).Select(i => (short)(i % 2 == 0 ? i : -i))], 8000)));
        string m4a = Path.Combine(_tempRoot, "note.m4a");
        File.WriteAllBytes(m4a, new byte[4096]);
        var tools = new ElementTools(audioCodec: codec);

        using AudioElementViewModel readable = Create<AudioElementViewModel>(CanvasItemType.Audio, null, tools, filePath: wav);
        using AudioElementViewModel unreadable = Create<AudioElementViewModel>(CanvasItemType.Audio, null, tools, filePath: m4a);
        for (int i = 0; i < 200 && readable.SpectrumBars.Count == 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(32, readable.SpectrumBars.Count);
        Assert.True(readable.SpectrumBars[^1].Height > readable.SpectrumBars[0].Height);
        Assert.Empty(unreadable.SpectrumBars);
    }

    [Fact]
    public void Audio_HasOneCleanUpEntry_EnhanceWithPresets_AndNoSeparateCleanAudio()
    {
        string wav = Path.Combine(_tempRoot, "voice.wav");
        File.WriteAllBytes(wav, [1, 2, 3]);
        var tools = new ElementTools(audioEnhance: new FakeAudioEnhance(), audioClipEditor: new FakeAudioClipEditor());
        using AudioElementViewModel audio = Create<AudioElementViewModel>(CanvasItemType.Audio, null, tools, filePath: wav);

        IReadOnlyList<ActionDescriptor> actions = audio.GetActions(Board().CreateActionContext());
        Assert.DoesNotContain(actions, a => a.Id == "audio.clean");
        ActionDescriptor enhance = actions.Single(a => a.Id == "audio.enhance");
        Assert.True(enhance.IsEnabled);
        Assert.Equal(["Clean voice", "Podcast"], enhance.Children.Select(c => c.Label));
        Assert.Equal(AudioEnhancePreset.CleanVoice, enhance.Children[0].CommandParameter);
        Assert.Single(actions, a => a.Label.Contains("Clean", StringComparison.OrdinalIgnoreCase) || a.Children.Any(c => c.Label.Contains("Clean", StringComparison.OrdinalIgnoreCase)));
        Assert.True(actions.Single(a => a.Id == "audio.trimSilence").IsEnabled);

        using AudioElementViewModel bare = Create<AudioElementViewModel>(CanvasItemType.Audio, null, filePath: wav);
        ActionDescriptor unavailable = bare.GetActions(Board().CreateActionContext()).Single(a => a.Id == "audio.enhance");
        Assert.False(unavailable.IsEnabled);
        Assert.StartsWith("Not available", unavailable.ToolTip);
    }

    [Fact]
    public async Task EnhanceAndTrim_AddTheApprovedResultAsANewLinkedCard_AndLeaveTheOriginalUntouched()
    {
        string wav = Path.Combine(_tempRoot, "memo.wav");
        File.WriteAllBytes(wav, [1, 2, 3]);
        var enhance = new FakeAudioEnhance();
        var tools = new ElementTools(audioEnhance: enhance, audioClipEditor: new FakeAudioClipEditor());
        (ElementContentBoard harness, Board pad) = await ElementContentBoard.CreateWithPadAsync(
            _vault, _bus, _notifications, tools,
            padId => [CanvasItem.Create(padId, CanvasItemType.Audio, "Memo", CanvasRect.Create(0, 0, 300, 180), StorageMode.ExternalLinked, _now, filePath: wav)]);
        AudioElementViewModel memo = Assert.IsType<AudioElementViewModel>(harness.Board.Items.Single());

        // The old "Clean Audio" entry (popover button) runs the same path: Enhance ▸ Clean voice.
        harness.Board.SelectItem(memo, additive: false);
        await ((AsyncRelayCommand)harness.Board.CleanPrimaryAudioCommand).ExecuteAsync(null);
        Assert.Equal([AudioEnhancePreset.CleanVoice], enhance.Runs);
        Assert.Equal(2, harness.Board.Items.Count);
        CanvasItemViewModel cleaned = harness.Board.Items[1];
        Assert.Equal("Memo (Clean voice)", cleaned.Title);
        Assert.Equal(CanvasItemType.Audio, cleaned.ItemType);
        Assert.True(cleaned.HasFileOnDisk);
        Assert.Single(harness.Board.Connections);
        Assert.Equal(wav, memo.ResolvedFilePath);

        await memo.TrimSilenceAsync();
        Assert.Equal(3, harness.Board.Items.Count);
        Assert.Equal("Memo (trimmed)", harness.Board.Items[2].Title);
        Assert.Equal(pad.Id, harness.Board.Items[2].BoardId);
        Assert.False(memo.Job.IsRunning);
    }

    // ------------------------------------------------------------------ Image: smart invert in dark themes

    [Fact]
    public async Task SmartInvert_FollowsTheSettingAndTheTheme_AndOnlyInvertsLineArt()
    {
        string png = Path.Combine(_tempRoot, "board.png");
        File.WriteAllBytes(png, TestPng.Create());
        var settings = new InMemorySettingsService(AppSettings.Default with { Theme = AppTheme.Dark, SmartInvertImagesInDarkThemes = false });
        var invert = new FakeImageInvert();
        var tools = new ElementTools(settings: settings, imageInvert: invert);
        using ImageElementViewModel image = Create<ImageElementViewModel>(CanvasItemType.Image, null, tools, filePath: png);

        await image.UpdateSmartInvertAsync();
        Assert.False(image.IsShowingInverted);

        await settings.SaveAsync(settings.Current with { SmartInvertImagesInDarkThemes = true });
        await image.UpdateSmartInvertAsync();
        Assert.True(image.IsShowingInverted);
        Assert.NotNull(image.DisplaySource);

        await settings.SaveAsync(settings.Current with { Theme = AppTheme.Light });
        await image.UpdateSmartInvertAsync();
        Assert.False(image.IsShowingInverted);

        Assert.False(ImageElementViewModel.ShouldInvert(settings.Current with { Theme = AppTheme.Dark }, new ImageInvertAnalysis(false, 0.4, 0.1, 0.5)));
        Assert.True(ImageElementViewModel.ShouldInvert(settings.Current with { Theme = AppTheme.Dracula }, new ImageInvertAnalysis(true, 0.9, 0.9, 0.02)));
    }

    // ------------------------------------------------------------------ File: font preview

    [Fact]
    [OneAtATime]
    public async Task FontFiles_ShowASampleAndWhatTheFontCovers_OtherFilesDoNot()
    {
        string ttf = Path.Combine(_tempRoot, "Amiri-Regular.ttf");
        string txt = Path.Combine(_tempRoot, "notes.txt");
        File.WriteAllBytes(ttf, [0, 1, 0, 0]);
        File.WriteAllBytes(txt, [65]);
        var tools = new ElementTools(fontPreview: new FakeFontPreview());

        using GenericFileElementViewModel font = Create<GenericFileElementViewModel>(CanvasItemType.File, null, tools, filePath: ttf);
        await font.LoadFontPreviewAsync();
        Assert.True(font.IsFontFile);
        Assert.True(font.HasFontPreview);
        Assert.Contains("Amiri Regular", font.FontSummary);
        Assert.Contains("Arabic", font.FontSummary);
        Assert.Null(font.FontPreviewStatus);

        using GenericFileElementViewModel other = Create<GenericFileElementViewModel>(CanvasItemType.File, null, tools, filePath: txt);
        await other.LoadFontPreviewAsync();
        Assert.False(other.IsFontFile);
        Assert.False(other.HasFontPreview);
    }

    // ------------------------------------------------------------------ Audio popup: spectrogram seek and transcript search

    [Fact]
    public async Task Spectrogram_MapsClicksToTimes_SelectsRanges_AndSeeksThePlayer()
    {
        string wav = Path.Combine(_tempRoot, "talk.wav");
        File.WriteAllBytes(wav, [1, 2, 3]);
        var tools = new ElementTools(spectrogram: new FakeSpectrogram { Duration = TimeSpan.FromSeconds(20) }, audioClipEditor: new FakeAudioClipEditor());
        QuickPreviewViewModel preview = Preview(tools);
        using AudioElementViewModel audio = Create<AudioElementViewModel>(CanvasItemType.Audio, null, tools, filePath: wav);

        preview.Open(audio);
        Assert.True(preview.CanShowSpectrogram);
        await ((AsyncRelayCommand)preview.ToggleSpectrogramCommand).ExecuteAsync(null);
        Assert.True(preview.IsSpectrogramVisible);
        Assert.NotNull(preview.SpectrogramSource);
        Assert.Equal(20, preview.SpectrogramDurationSeconds);

        Assert.Equal(TimeSpan.FromSeconds(5), preview.SpectrogramTimeAt(100, 400));
        Assert.Equal(TimeSpan.FromSeconds(20), preview.SpectrogramTimeAt(900, 400));

        double? seeked = null;
        preview.MediaSeekRequested += (_, s) => seeked = s;
        preview.SeekTo(preview.SpectrogramTimeAt(200, 400).TotalSeconds);
        Assert.Equal(10, seeked);

        preview.SetSpectrogramSelection(300, 100, 400);
        Assert.Equal(5, preview.SelectionStartSeconds);
        Assert.Equal(15, preview.SelectionEndSeconds);
        Assert.True(preview.CutSelectionCommand.CanExecute(null));

        preview.Close();
        Assert.False(preview.IsSpectrogramVisible);
        Assert.False(preview.HasSpectrogramSelection);
    }

    [Fact]
    public void TranscriptSearch_FindsMatchingSegments_AndStepsThroughThem()
    {
        string wav = Path.Combine(_tempRoot, "meeting.wav");
        File.WriteAllBytes(wav, [1, 2, 3]);
        var tools = new ElementTools(textSearch: new FakeTextSearch());
        QuickPreviewViewModel preview = Preview(tools);
        using AudioElementViewModel audio = Create<AudioElementViewModel>(CanvasItemType.Audio, null, tools, filePath: wav);
        preview.Open(audio);
        preview.TranscriptSegments.Add(new TranscriptSegmentItemViewModel(new TimestampedTranscriptSegment(0, 0, 2, "Welcome to the budget review")));
        preview.TranscriptSegments.Add(new TranscriptSegmentItemViewModel(new TimestampedTranscriptSegment(1, 2, 5, "Next item")));
        preview.TranscriptSegments.Add(new TranscriptSegmentItemViewModel(new TimestampedTranscriptSegment(2, 5, 9, "Budget approved")));

        Assert.True(preview.BeginTranscriptSearch());
        preview.TranscriptSearchQuery = "budget";

        Assert.Equal([true, false, true], preview.TranscriptSegments.Select(s => s.IsSearchMatch));
        Assert.Equal("1 of 2", preview.TranscriptSearchStatus);
        Assert.Equal(0, preview.MediaPositionSeconds);
        preview.FindNextInTranscriptCommand.Execute(null);
        Assert.Equal("2 of 2", preview.TranscriptSearchStatus);
        Assert.Equal(5, preview.MediaPositionSeconds);

        preview.TranscriptSearchQuery = "nothing here";
        Assert.Equal("No matches", preview.TranscriptSearchStatus);
    }

    // ------------------------------------------------------------------ helpers

    private T Create<T>(CanvasItemType type, string? text, ElementTools? tools = null, string? filePath = null)
        where T : CanvasItemViewModel
    {
        CanvasItem model = Item(type, typeof(T) == typeof(BulletListElementViewModel) ? "Bullets" : type.ToString(), text, filePath);
        var services = new ElementServices(_vault, _bus, _notifications, NullLogger.Instance) { Tools = tools };
        return Assert.IsType<T>(ElementRegistry.Default.CreateViewModel(model, services));
    }

    private CanvasItem Item(CanvasItemType type, string title, string? text, string? filePath = null) =>
        CanvasItem.Create(
            _boardId,
            type,
            title,
            CanvasRect.Create(10, 20, 300, 200),
            filePath is null ? StorageMode.Inline : StorageMode.ExternalLinked,
            _now,
            textContent: text,
            filePath: filePath,
            originalFileName: filePath is null ? null : Path.GetFileName(filePath));

    private QuickPreviewViewModel Preview(ElementTools tools) =>
        new(new QuickPreviewResolver(_vault), new FakeShellLauncher(), new InMemorySettingsService(), _bus, _notifications,
            NullLogger<QuickPreviewViewModel>.Instance, elementTools: tools);

    /// <summary>A board only for building action contexts (no storage is touched).</summary>
    private BoardViewModel Board() => _board ??= ElementContentBoard.Create(_vault, _bus, _notifications);

    private BoardViewModel? _board;
}
