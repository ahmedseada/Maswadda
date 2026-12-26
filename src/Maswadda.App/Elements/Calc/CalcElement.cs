using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Lines of text; each one that is a calculation shows its answer beside it.</summary>
public sealed class CalcElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Calc;
    public override string DisplayName => "Calc";
    public override IReadOnlyList<string> OtherNames => ["calculator", "calculation", "math", "sum", "percent", "budget", "حاسبة", "حساب", "مجموع"];
    public override string Description => "A calculator you write in: each line shows its answer, with names, percent and a total";
    public override string BadgeColor => "#0891B2";
    public override string IconKey => "IconElementCalc";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 12;
    public override Size DefaultSize => new(300, 200);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting | ElementCapabilities.Direction | ElementCapabilities.EditableText;
    public override string? ResourceDictionaryPath => "Elements/Calc/CalcElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new CalcElementViewModel(this, model, services);
}

/// <summary>Keeps the answers of <see cref="CalcSheet"/> up to date while the text is typed. Only the text is stored.</summary>
public sealed class CalcElementViewModel : CanvasItemViewModel
{
    /// <summary>How long "Copied" stands in the place of an answer.</summary>
    public static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(1.2);

    private IReadOnlyList<CalcLine> _answers = [];
    private int _copiedLine = -1;
    private int _round;
    private int _copies;

    public CalcElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextAlign))
            {
                OnPropertyChanged(nameof(LineAlign));
            }
        };
        CopyAnswerCommand = new RelayCommand<object>(p => CopyAnswer(p as int? ?? -1), onError: ex => Notifications.ReportCrash("Copy Answer", ex));
        CopyWithAnswersCommand = new RelayCommand(() => Copy(CalcSheet.WithAnswers(TextContent, Answers)), () => Answers.Any(a => a.IsAnswer), ex => Notifications.ReportCrash("Copy with Answers", ex));
    }

    /// <summary>Copies the answer of the line with this index.</summary>
    public ICommand CopyAnswerCommand { get; }

    public ICommand CopyWithAnswersCommand { get; }

    /// <summary>One for each line of the text.</summary>
    public IReadOnlyList<CalcLine> Answers
    {
        get => _answers;
        private set => SetProperty(ref _answers, value);
    }

    /// <summary>The line whose answer was just copied; -1 for none.</summary>
    public int CopiedLine
    {
        get => _copiedLine;
        private set => SetProperty(ref _copiedLine, value);
    }

    /// <summary>The last calculation, for tests.</summary>
    public Task Calculation { get; private set; } = Task.CompletedTask;

    /// <summary>The lines begin at the side where reading begins, so that the answers have the other side; only a choice changes that.</summary>
    public TextAlignment LineAlign => IsRtl && VisualTextAlign != TextAlignment.Center ? TextAlignment.Left : VisualTextAlign;

    // Braces of {{names}} are no program: an Arabic sheet stays from right to left.
    protected override bool SwitchesToLeftToRightWhenCodeTyped => false;

    protected override string ContentName => "its lines";

    public override string ToMarkdown() => MarkdownBlocks.Heading(Title) + MarkdownBlocks.Fence(CalcSheet.WithAnswers(TextContent, Answers));

    protected override void LoadElementData() => Calculate();

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        Calculate();
    }

    protected override void OnVariablesChanged() => Calculate();

    private void Calculate()
    {
        int round = ++_round;
        string? text = TextContent;
        if (string.IsNullOrWhiteSpace(text))
        {
            Answers = [];
            return;
        }

        Calculation = CalculateAsync(text, round);
    }

    private async Task CalculateAsync(string text, int round)
    {
        IReadOnlyList<CalcLine> answers = await Task.Run(() => CalcSheet.Compute(text, ValueOf));
        await DeliveryBus.RunOnUiAsync(() =>
        {
            if (round == _round)
            {
                Answers = answers;
            }

            return Task.CompletedTask;
        });
    }

    // A secret stays a name here: its value must not be read off an answer.
    private string? ValueOf(string name) => AllVariables?.Find(name, BoardId) is { IsSecret: false } found ? found.Stored : null;

    private void CopyAnswer(int line)
    {
        if (line >= 0 && line < Answers.Count && Answers[line].IsAnswer && Copy(Answers[line].Plain))
        {
            _ = ShowCopiedAsync(line);
        }
    }

    private bool Copy(string text)
    {
        if (GetAppService<IClipboardPort>() is not { } clipboard)
        {
            return false;
        }

        clipboard.SetText(text);
        return true;
    }

    private async Task ShowCopiedAsync(int line)
    {
        int copy = ++_copies;
        CopiedLine = line;
        await Task.Delay(CopiedFor);
        if (copy == _copies)
        {
            CopiedLine = -1;
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add("calc.copy", "Copy with Answers", CopyWithAnswersCommand, ActionGroups.Element, 0,
            ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette, toolTip: "Copy all lines, each with its answer");
    }
}
