using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Text note (also the header-less "Quick Text" created by double-clicking the canvas).</summary>
public sealed class TextElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Text;
    public override string DisplayName => "Note";
    public override string? SettingsKey => nameof(AppSettings.DefaultFontSize);
    public override IReadOnlyList<string> OtherNames => ["text", "sticky", "memo", "ملاحظة", "نص"];
    public override string Description => "Text note with formatting, colours and style presets (Ctrl+N)";
    public override string BadgeColor => "#2563EB";
    public override string IconKey => "IconNote";
    public override ElementCategory Category => ElementCategory.Text;
    public override int SliderOrder => 0;
    public override bool IsPrimaryInSlider => true;
    public override string? Shortcut => "Ctrl+N";

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.TextFormatting | ElementCapabilities.EditableText | ElementCapabilities.Direction | ElementCapabilities.Minimal;

    public override string? ResourceDictionaryPath => "Elements/Text/TextElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new TextElementViewModel(this, model, services);

    public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Board.CreateTextNoteAtAsync(context.Center.X - 140, context.Center.Y - 85);
    }
}

/// <summary>Text note: in-place editing, the Callout/Banner style presets and the text AI actions.</summary>
public sealed class TextElementViewModel : CanvasItemViewModel
{
    public TextElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ApplyStylePresetCommand = new AsyncRelayCommand<string>(ApplyStylePresetAsync, onError: ex => Notifications.ReportCrash("Apply Style Preset", ex));
        CleanTextCommand = new AsyncRelayCommand(CleanTextAsync, onError: ex => Notifications.ReportCrash("Clean Text", ex));
        CopyAsImageCommand = new AsyncRelayCommand(CopyAsImageAsync, onError: ex => Notifications.ReportCrash("Copy as Image", ex));
    }

    /// <summary>What "Clean Text" fixes: invisible and odd characters, decomposed letters and line ends (never words).</summary>
    public const TextCleanOptions CleanOptions = TextCleanOptions.Default | TextCleanOptions.LineEnds;

    /// <summary>Applies one of <see cref="ElementStylePresets"/> (parameter: preset key) to this card.</summary>
    public ICommand ApplyStylePresetCommand { get; }

    /// <summary>Shows what would be cleaned (invisible characters, odd spaces, …) and applies it when the user agrees.</summary>
    public ICommand CleanTextCommand { get; }

    /// <summary>Renders the note as a correctly shaped (Arabic-aware) text sticker PNG and copies it to the clipboard.</summary>
    public ICommand CopyAsImageCommand { get; }

    public override bool CanFormat => true;

    protected override TidyResult Tidy(string text) => new(ContentTidy.Note(text));

    protected override string ContentName => "its text";

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        BoardViewModel b = context.Board;
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        actions.Add(new ActionDescriptor("text.stylePreset", "Style Preset")
        {
            Group = ActionGroups.Element,
            Order = 0,
            ToolTip = "One-click card looks (Callout, Banner) or back to theme colours",
            Children = ElementStylePresets.All
                .Select(p => new ActionDescriptor($"text.stylePreset.{p.Key}", p.Label, ApplyStylePresetCommand, p.Key))
                .ToList()
        });

        actions.Add(new ActionDescriptor("text.clean", "Clean Text", CleanTextCommand)
        {
            Group = ActionGroups.Element,
            Order = 10,
            Placement = Everywhere,
            IsEnabled = Tools?.TextCleaner is not null && !string.IsNullOrEmpty(TextContent),
            ToolTip = Tools?.TextCleaner is null
                ? "Not available: the text cleaner is not installed in this build."
                : "Remove invisible characters, odd spaces and stray control marks; shows what changes before applying"
        });
        actions.Add(new ActionDescriptor("text.copyAsImage", "Copy as Image", CopyAsImageCommand)
        {
            Group = ActionGroups.Element,
            Order = 20,
            Placement = Everywhere,
            IsEnabled = Tools?.TextSticker is not null && Tools.Clipboard is not null,
            ToolTip = Tools?.TextSticker is null
                ? "Not available: the text sticker renderer is not installed in this build."
                : "Copy the note as a picture with correctly joined Arabic, ready to paste into chats and documents"
        });

        actions.Add("ai.translate", "Translate Arabic ↔ English (Idrak)", b.TranslatePrimaryCardCommand, ActionGroups.Ai, 0, Everywhere,
            parameter: "AutoFlip", toolTip: "Translate Arabic ↔ English & flip RTL/LTR (Idrak)", requiresAi: true);
        actions.Add("ai.autoTitle", "Condense Auto-Title (Idrak)", b.AutoTitlePrimaryCardCommand, ActionGroups.Ai, 10, Everywhere,
            toolTip: "Condense card into crisp 4-6 word title (Idrak)", requiresAi: true);
        actions.Add(new ActionDescriptor("ai.rewrite", "Rewrite As (Idrak)")
        {
            Group = ActionGroups.Ai,
            Order = 20,
            Placement = Everywhere,
            RequiresAi = true,
            ToolTip = "Rewrite card format/register (Idrak)",
            Children =
            [
                new ActionDescriptor("ai.rewrite.formalArabic", "Formal Arabic", b.RewritePrimaryAsCommand, "FormalArabic"),
                new ActionDescriptor("ai.rewrite.executiveBullets", "Executive Bullets", b.RewritePrimaryAsCommand, "ExecutiveBullets"),
                new ActionDescriptor("ai.rewrite.markdownTable", "Markdown Table", b.RewritePrimaryAsCommand, "MarkdownTable"),
                new ActionDescriptor("ai.rewrite.actionChecklist", "Action Checklist", b.RewritePrimaryAsCommand, "ActionChecklist")
            ]
        });
        // "Suggest Bullet List" is not offered here: Rewrite As ▸ Executive Bullets / Action Checklist and the AI
        // workbench's Suggest Bullets cover it (one place each; shell QA C5).
        actions.Add("ai.summarize", "Summarize to Linked Card (Idrak)", b.SummarizePrimaryTextCommand, ActionGroups.Ai, 40, Everywhere,
            toolTip: "Create linked summary card (Idrak)", requiresAi: true);
        actions.Add("ai.speak", "Speak Card via Neural TTS", b.SynthesizeSpeechFromPrimaryCommand, ActionGroups.Ai, 50, Everywhere,
            toolTip: "Synthesize playable VITS Audio card (L2.18)", requiresAi: true);
        actions.Add("ai.fim", "Fill-in-the-Middle Complete", b.FimCompletePrimaryCommand, ActionGroups.Ai, 60, Everywhere,
            shortcut: "Ctrl+Space", toolTip: "Neighbor-aware Fill-in-the-Middle", requiresAi: true);

        // Branch AI sits with the text AI actions in the popover.
        if (actions.Find("ai.branch") is { } branch)
        {
            actions.Add(branch with { Placement = Everywhere });
        }
    }

    /// <summary>Clean Text: preview the fixes, apply only when the user agrees.</summary>
    public async Task CleanTextAsync()
    {
        if (Tools?.TextCleaner is not { } cleaner || string.IsNullOrEmpty(TextContent))
        {
            return;
        }

        TextCleanResult result = cleaner.Clean(TextContent, CleanOptions);
        if (!result.Changed)
        {
            Notifications.Publish("Clean Text", "The text was already clean.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        bool apply = await Tools.ConfirmAsync("Clean Text", $"{result.Describe()}.\n\nApply these fixes to \"{Title}\"?", "Apply", "Cancel");
        if (!apply)
        {
            return;
        }

        TextContent = result.Text;
        await CommitEditsAsync();
        Notifications.Publish("Text Cleaned", result.Describe(), ToastSeverity.Success, NotificationCategory.Feature);
    }

    /// <summary>The sticker request for this note: its text, direction and colours (card ink on the card background, else dark on white).</summary>
    public TextStickerRequest BuildStickerRequest()
    {
        string text = Filled(string.IsNullOrWhiteSpace(TextContent) ? Title : TextContent);
        string ink = ColorValue.TryParse(EffectiveTextColor, out ColorValue inkColour) ? inkColour.ToHex() : "#1E1E1E";
        string background = ColorValue.TryParse(BackgroundColor, out ColorValue bg) ? bg.ToHex() : "#FFFFFF";
        return new TextStickerRequest(text, TextColorHex: ink, BackgroundHex: background, RightToLeft: IsRtl);
    }

    /// <summary>Copy as Image: renders the sticker (progress + Cancel on the card) and copies the PNG.</summary>
    public async Task CopyAsImageAsync()
    {
        if (Tools?.TextSticker is not { } sticker || Tools.Clipboard is not { } clipboard)
        {
            return;
        }

        TextStickerRequest request = BuildStickerRequest();
        AiResult<TextStickerImage>? result = null;
        bool finished = await Job.RunAsync("Rendering the note as an image…", async ct =>
        {
            result = await Task.Run(() => sticker.RenderAsync(request, ct), ct).ConfigureAwait(true);
        });

        if (!finished)
        {
            return;
        }

        if (result is not { IsSuccess: true })
        {
            Notifications.Publish("Copy as Image", result?.Message ?? "The note could not be rendered.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"maswadda-note-{Id:N}.png");
        await System.IO.File.WriteAllBytesAsync(path, result.Value!.Png);
        clipboard.SetImageFromFile(path);
        Notifications.Publish("Copied as Image", $"{result.Value.Width}×{result.Value.Height} picture of \"{Title}\" is on the clipboard.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private async Task ApplyStylePresetAsync(string? key)
    {
        if (ElementStylePresets.Find(key) is not { } preset)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Model.SetAccentColor(preset.AccentColor, now);
        Model.SetBorderColor(preset.BorderColor, now);
        Model.SetBackgroundColor(preset.BackgroundColor, now);
        RefreshFromModel();
        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }
    }
}
