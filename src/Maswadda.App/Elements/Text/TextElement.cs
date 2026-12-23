using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Text note (also the header-less "Quick Text" created by double-clicking the canvas).</summary>
public sealed class TextElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Text;
    public override string DisplayName => "Note";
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
    }

    /// <summary>Applies one of <see cref="ElementStylePresets"/> (parameter: preset key) to this card.</summary>
    public ICommand ApplyStylePresetCommand { get; }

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
        actions.Add("ai.suggestBullets", "Suggest Bullet List (Idrak)", b.SuggestBulletsForPrimaryCommand, ActionGroups.Ai, 30, Everywhere,
            toolTip: "Suggest bullet list from note title (Idrak)", requiresAi: true);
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
