using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// The per-card "Frame" property (Standard | Frameless): stored in the common card metadata, overriding the element's
/// default chrome, toggled for the whole selection by the "card.frameless" action, and kept across save and reload.
/// </summary>
public sealed class FramelessCardTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaFramelessTests_{Guid.NewGuid():N}");
    private readonly FakeVaultStorageService _vault;
    private readonly DateTimeOffset _now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public FramelessCardTests()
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

    // ------------------------------------------------------------------ metadata

    [Fact]
    public void Metadata_StoresAFrameOnlyWhenItDiffersFromTheElementDefault()
    {
        CardMetadata frameless = CardMetadata.Empty.WithFrame(CardFrame.Frameless, CardFrame.Standard);
        Assert.Equal(CardFrame.Frameless, frameless.FrameOverride);
        Assert.Equal(CardFrame.Frameless, frameless.EffectiveFrame(CardFrame.Standard));
        Assert.Contains("\"frame\":\"frameless\"", frameless.ToJson());

        // Back to the element default: nothing is stored.
        CardMetadata back = frameless.WithFrame(CardFrame.Standard, CardFrame.Standard);
        Assert.Null(back.FrameOverride);
        Assert.Null(back.ToJson());

        // A frameless-by-default element (stickers) stores "standard" when the user asks for the frame.
        CardMetadata framedSticker = CardMetadata.Empty.WithFrame(CardFrame.Standard, CardFrame.Frameless);
        Assert.Equal(CardFrame.Standard, framedSticker.EffectiveFrame(CardFrame.Frameless));
        Assert.Contains("\"frame\":\"standard\"", framedSticker.ToJson());
    }

    [Fact]
    public void Metadata_FrameRoundTrips_WithReactionsAndUnknownProperties_AndToleratesOddValues()
    {
        string json = CardMetadata.Parse("{\"futureFlag\":7,\"reactions\":[{\"emoji\":\"🔥\",\"count\":2}]}")
            .WithFrame(CardFrame.Frameless, CardFrame.Standard)
            .ToJson()!;

        CardMetadata reparsed = CardMetadata.Parse(json);
        Assert.Equal(CardFrame.Frameless, reparsed.FrameOverride);
        Assert.Equal(2, reparsed.Reactions.Single().Count);
        Assert.Contains("futureFlag", json);

        Assert.Equal(CardFrame.Frameless, CardMetadata.Parse("{\"frame\":\"FRAMELESS\"}").FrameOverride);
        Assert.Equal(CardFrame.Frameless, CardMetadata.Parse("{\"frame\":\"bare\"}").FrameOverride);
        Assert.Null(CardMetadata.Parse("{\"frame\":\"wobbly\"}").FrameOverride);
        Assert.Null(CardMetadata.Parse("{\"frame\":\"wobbly\"}").ToJson());
        Assert.DoesNotContain("hasReactions", json);
    }

    // ------------------------------------------------------------------ view model

    [Theory]
    [InlineData(CanvasItemType.Text)]
    [InlineData(CanvasItemType.Code)]
    [InlineData(CanvasItemType.Image)]
    [InlineData(CanvasItemType.Link)]
    [InlineData(CanvasItemType.BulletList)]
    [InlineData(CanvasItemType.TaskList)]
    [InlineData(CanvasItemType.TreeView)]
    [InlineData(CanvasItemType.FolderShortcut)]
    [InlineData(CanvasItemType.AppShortcut)]
    [InlineData(CanvasItemType.BoardPortal)]
    [InlineData(CanvasItemType.Audio)]
    [InlineData(CanvasItemType.Video)]
    [InlineData(CanvasItemType.Pdf)]
    [InlineData(CanvasItemType.File)]
    public void EveryElement_CanBeMadeFrameless_AndBack(CanvasItemType type)
    {
        using CanvasItemViewModel vm = Create(Item(type));
        Assert.Equal(CardFrame.Standard, vm.DefaultFrame);
        Assert.False(vm.IsFrameless);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.ApplyFrame(CardFrame.Frameless, _now);
        Assert.True(vm.IsFrameless);
        Assert.Equal(CardFrame.Frameless, vm.EffectiveFrame);
        Assert.Equal(CardFrame.Frameless, CardMetadata.Parse(vm.Model.Metadata).FrameOverride);
        Assert.Contains(nameof(CanvasItemViewModel.IsFrameless), changed);

        vm.ApplyFrame(CardFrame.Standard, _now);
        Assert.False(vm.IsFrameless);
        Assert.Null(vm.Model.Metadata);
    }

    [Fact]
    public void FramelessDefault_FromTheDefinition_CanBeOverriddenPerCard()
    {
        using CanvasItemViewModel sticker = new StickerDefinition().CreateViewModel(Item(CanvasItemType.QrCode), Services());
        Assert.True(sticker.IsFrameless);
        Assert.Null(sticker.FrameOverride);

        sticker.ApplyFrame(CardFrame.Standard, _now);
        Assert.False(sticker.IsFrameless);
        Assert.Equal(CardFrame.Standard, sticker.FrameOverride);
        Assert.Contains("standard", sticker.Model.Metadata);
    }

    [Fact]
    public async Task FramelessAction_IsCheckable_InThePopoverAndContextMenu_WithItsShortcut()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        using CanvasItemViewModel vm = Create(Item(CanvasItemType.Text));
        ActionDescriptor? Find(ActionPlacement placement) =>
            vm.GetActions(new ElementActionContext(harness.Board, IsAiEnabled: false, OpenPreviewOnDoubleClick: true), placement)
                .SingleOrDefault(a => a.Id == "card.frameless");

        ActionDescriptor? popover = Find(ActionPlacement.Popover);
        Assert.NotNull(popover);
        Assert.NotNull(Find(ActionPlacement.ContextMenu));
        Assert.Equal(false, popover!.IsChecked);
        Assert.Equal("Ctrl+Shift+B", popover.Shortcut);
        Assert.Equal("Frameless", popover.Label);

        vm.ApplyFrame(CardFrame.Frameless, _now);
        Assert.Equal(true, Find(ActionPlacement.ContextMenu)!.IsChecked);
    }

    // ------------------------------------------------------------------ board (real SQLite)

    [Fact]
    public async Task Board_TogglesTheWholeSelection_AndTheFramePersistsAcrossReload()
    {
        await using PadWorkspaceHarness harness = await PadWorkspaceHarness.CreateAsync();
        Board pad = await harness.CreatePadAsync("Frames");
        CanvasItem note = CanvasItem.Create(pad.Id, CanvasItemType.Text, "Note", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _now, textContent: "a");
        CanvasItem code = CanvasItem.Create(pad.Id, CanvasItemType.Code, "Code", CanvasRect.Create(400, 0, 300, 200), StorageMode.Inline, _now, textContent: "b");
        note.SetMetadata(CardMetadata.Empty.AddReaction("👍").ToJson(), _now);
        await harness.Items.SaveAsync(note);
        await harness.Items.SaveAsync(code);

        BoardViewModel board = harness.Board;
        board.LoadSnapshot((await harness.Workspace.LoadBoardAsync(pad.Id))!);
        CanvasItemViewModel noteVm = board.Items.Single(i => i.Id == note.Id);
        CanvasItemViewModel codeVm = board.Items.Single(i => i.Id == code.Id);
        board.SelectItem(noteVm, additive: false);
        board.SelectItem(codeVm, additive: true);

        Assert.True(board.ToggleSelectedFramelessCommand.CanExecute(null));
        await board.ToggleSelectedFramelessAsync();
        Assert.True(noteVm.IsFrameless);
        Assert.True(codeVm.IsFrameless);

        CardMetadata storedNote = CardMetadata.Parse((await harness.Items.GetByIdAsync(note.Id))!.Metadata);
        Assert.Equal(CardFrame.Frameless, storedNote.FrameOverride);
        Assert.Equal("👍", storedNote.Reactions.Single().Emoji);
        Assert.Equal(CardFrame.Frameless, CardMetadata.Parse((await harness.Items.GetByIdAsync(code.Id))!.Metadata).FrameOverride);

        // A fresh load (restart) shows both cards frameless, reactions intact.
        board.LoadSnapshot((await harness.Workspace.LoadBoardAsync(pad.Id))!);
        Assert.All(board.Items, i => Assert.True(i.IsFrameless));
        Assert.True(board.Items.Single(i => i.Id == note.Id).HasReactions);

        // Mixed selection: the primary card decides, everything becomes uniform; toggling back clears the override.
        CanvasItemViewModel reloadedNote = board.Items.Single(i => i.Id == note.Id);
        CanvasItemViewModel reloadedCode = board.Items.Single(i => i.Id == code.Id);
        reloadedCode.ApplyFrame(CardFrame.Standard, _now);
        board.SelectItem(reloadedCode, additive: false);
        board.SelectItem(reloadedNote, additive: true); // the last card clicked is the primary one
        Assert.Same(reloadedNote, board.PrimarySelectedItem);
        await board.ToggleSelectedFramelessAsync();
        Assert.False(reloadedNote.IsFrameless);
        Assert.False(reloadedCode.IsFrameless);
        Assert.Null(CardMetadata.Parse((await harness.Items.GetByIdAsync(code.Id))!.Metadata).FrameOverride);
        Assert.Equal("👍", CardMetadata.Parse((await harness.Items.GetByIdAsync(note.Id))!.Metadata).Reactions.Single().Emoji);
    }

    private CanvasItemViewModel Create(CanvasItem item) => ElementRegistry.Default.CreateViewModel(item, Services());

    private ElementServices Services() => new(_vault, new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance);

    private CanvasItem Item(CanvasItemType type) =>
        CanvasItem.Create(Guid.NewGuid(), type, type.ToString(), CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _now, textContent: "x");

    private sealed class StickerDefinition : ElementDefinition
    {
        public override CanvasItemType Type => CanvasItemType.QrCode;
        public override string DisplayName => "Sticker";
        public override bool ShowInSlider => false;
        public override ElementChromeMode ChromeMode => ElementChromeMode.Frameless;

        protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
            new GenericElementViewModel(this, model, services);
    }
}
