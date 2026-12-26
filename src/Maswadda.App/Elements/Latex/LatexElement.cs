using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using WpfMath.Parsers;
using XamlMath.Exceptions;

namespace Maswadda.App.Elements;

/// <summary>LaTeX: a formula rendered with WpfMath, display or inline, with validation errors by line and column.</summary>
public sealed class LatexElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Latex;
    public override string DisplayName => "LaTeX";
    public override IReadOnlyList<string> OtherNames => ["equation", "formula", "math", "معادلة", "رياضيات"];
    public override string Description => "Math formula from LaTeX, rendered on the card; display or inline style; Copy as LaTeX";
    public override string BadgeColor => "#2563EB";
    public override string IconKey => "IconElementLatex";
    public override ElementCategory Category => ElementCategory.Text;
    public override int SliderOrder => 40;
    public override Size DefaultSize => new(360, 200);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Latex/LatexElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => LatexElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new LatexElementCore(new LatexElementData { Source = string.Empty }).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new LatexElementViewModel(this, model, services);
}

/// <summary>
/// LaTeX element: the source editor validates as you type (structure checks from <see cref="LatexElementCore"/>, then the
/// WpfMath parser) and the card renders the last valid formula. Display mode centres it at full size, inline mode aligns
/// it left at a smaller size. "Copy as LaTeX" gives <c>\[ … \]</c> or <c>\( … \)</c>.
/// </summary>
public sealed partial class LatexElementViewModel : CoreElementViewModel<LatexElementCore>
{
    private string _source = string.Empty;
    private string _renderedFormula = string.Empty;
    private IReadOnlyList<ElementDiagnostic> _diagnostics = [];

    public LatexElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        Action<Exception> onError = ex => Notifications.ReportCrash("LaTeX", ex);
        ToggleDisplayModeCommand = new AsyncRelayCommand(() => ChangeAsync(() => Latex.ToggleDisplayMode()), onError: onError);
        IncreaseFontSizeCommand = new AsyncRelayCommand(() => ChangeAsync(() => Latex.SetFontSize(Latex.Data.FontSize + 2)), onError: onError);
        DecreaseFontSizeCommand = new AsyncRelayCommand(() => ChangeAsync(() => Latex.SetFontSize(Latex.Data.FontSize - 2)), onError: onError);
        CopyAsLatexCommand = new RelayCommand(CopyAsLatex, onError: onError);
    }

    public ICommand ToggleDisplayModeCommand { get; }
    public ICommand IncreaseFontSizeCommand { get; }
    public ICommand DecreaseFontSizeCommand { get; }

    /// <summary>Copies the formula with math delimiters: <c>\[ … \]</c> (display) or <c>\( … \)</c> (inline).</summary>
    public ICommand CopyAsLatexCommand { get; }

    private LatexElementCore Latex => ElementCore;

    /// <summary>The formula source (without $ delimiters; pasted delimiters are removed and set the mode on save).</summary>
    public string Source
    {
        get => _source;
        set
        {
            if (SetProperty(ref _source, value ?? string.Empty))
            {
                Validate();
            }
        }
    }

    /// <summary>The last formula that parsed (what the card renders while the source has errors).</summary>
    public string RenderedFormula
    {
        get => _renderedFormula;
        private set
        {
            if (SetProperty(ref _renderedFormula, value))
            {
                OnPropertyChanged(nameof(HasFormula));
            }
        }
    }

    public bool HasFormula => !string.IsNullOrWhiteSpace(_renderedFormula);

    public bool IsDisplayMode => Latex.IsDisplayMode;

    public string ModeLabel => IsDisplayMode ? "Display" : "Inline";

    public double FormulaFontSize => Latex.Data.FontSize;

    /// <summary>WpfMath scale: the font size in display mode, 80 % of it inline.</summary>
    public double FormulaScale => IsDisplayMode ? Latex.Data.FontSize : Math.Round(Latex.Data.FontSize * 0.8, 1);

    public HorizontalAlignment FormulaAlignment => IsDisplayMode ? HorizontalAlignment.Center : HorizontalAlignment.Left;

    public IReadOnlyList<ElementDiagnostic> Diagnostics
    {
        get => _diagnostics;
        private set
        {
            _diagnostics = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasErrors));
            OnPropertyChanged(nameof(ProblemText));
        }
    }

    public bool HasErrors => _diagnostics.Count > 0;

    /// <summary>"Line 1, column 7: This '{' is never closed." (first problem, with the count of others).</summary>
    public string? ProblemText => _diagnostics.Count switch
    {
        0 => null,
        1 => _diagnostics[0].ToString(),
        _ => $"{_diagnostics[0]} (+{_diagnostics.Count - 1} more)"
    };

    /// <summary>Structure checks first (with exact positions), then the WpfMath parser (positions found where possible).</summary>
    public static IReadOnlyList<ElementDiagnostic> ValidateFormula(string? source)
    {
        string text = source ?? string.Empty;
        IReadOnlyList<ElementDiagnostic> structural = LatexElementCore.ValidateSource(text);
        if (structural.Count > 0)
        {
            return structural;
        }

        try
        {
            WpfTeXFormulaParser.Instance.Parse(text, null);
            return [];
        }
        catch (TexException ex)
        {
            return [LocateParserError(text, ex.Message)];
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException or NullReferenceException)
        {
            return [new ElementDiagnostic(1, 1, "The formula could not be read: " + ex.Message)];
        }
    }

    protected override void OnCoreReloaded()
    {
        Source = Latex.Source;
        NotifyFormat();
    }

    protected override void WriteElementData()
    {
        Latex.SetSource(_source);
        base.WriteElementData();
        if (!string.Equals(_source, Latex.Source, StringComparison.Ordinal))
        {
            Source = Latex.Source; // pasted $…$ delimiters were removed
        }

        NotifyFormat();
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.preview", "Quick Preview", context.Board.PreviewPrimaryCommand);
    }

    public override bool CanFormat => true;

    protected override TidyResult Tidy(string text) => TidyCore(LatexElementCore.Load(text), text, core =>
    {
        core.SetSource(ContentTidy.Latex(core.Source));
        return null;
    });

    protected override string ContentName => "its formula";

    /// <summary>The size and the display mode stay: they are how a formula looks.</summary>
    protected override string? EmptyContent => new LatexElementCore(Latex.Data with { Source = string.Empty }).Save();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add("latex.copy", "Copy as LaTeX", CopyAsLatexCommand, ActionGroups.Element, 0, Everywhere,
            toolTip: @"Copy the formula with math delimiters (\[ … \] or \( … \))");
        actions.Add(new ActionDescriptor("latex.displayMode", "Display Style", ToggleDisplayModeCommand)
        {
            Group = ActionGroups.Element,
            Order = 10,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IsChecked = IsDisplayMode,
            ToolTip = "Centred block formula (off: inline)"
        });
    }

    private async Task ChangeAsync(Action change)
    {
        await ApplyAsync(_ => change(), reload: false);
        NotifyFormat();
    }

    private void CopyAsLatex()
    {
        Latex.SetSource(_source);
        if (!CopyText(Filled(Latex.ToLatex()), IsDisplayMode ? @"Display formula (\[ … \])" : @"Inline formula (\( … \))"))
        {
            Notifications.Publish("Copy as LaTeX", "The clipboard is not available.", ToastSeverity.Warning);
        }
    }

    protected override void OnVariablesChanged() => Validate();

    private void Validate()
    {
        (string body, _) = LatexElementCore.StripDelimiters(Filled(_source));
        IReadOnlyList<ElementDiagnostic> problems = body.Length == 0 ? [] : ValidateFormula(body); // no formula yet is no mistake
        Diagnostics = problems;
        if (problems.Count == 0)
        {
            RenderedFormula = body;
        }
    }

    private void NotifyFormat()
    {
        OnPropertyChanged(nameof(IsDisplayMode));
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(FormulaFontSize));
        OnPropertyChanged(nameof(FormulaScale));
        OnPropertyChanged(nameof(FormulaAlignment));
    }

    private static ElementDiagnostic LocateParserError(string source, string message)
    {
        string clean = message.Replace("  ", " ", StringComparison.Ordinal).Trim();
        Match command = UnknownCommandRegex().Match(clean);
        if (command.Success)
        {
            int at = source.IndexOf("\\" + command.Groups[1].Value, StringComparison.Ordinal);
            if (at >= 0)
            {
                return ElementDiagnostic.AtOffset(source, at, $"Unknown command \\{command.Groups[1].Value}.");
            }
        }

        Match environment = UnknownEnvironmentRegex().Match(clean);
        if (environment.Success)
        {
            string name = environment.Groups[1].Value;
            int at = source.IndexOf("\\begin{" + name, StringComparison.Ordinal);
            if (at >= 0)
            {
                return ElementDiagnostic.AtOffset(source, at, $"The \"{name}\" environment is not supported by the renderer.");
            }
        }

        return clean.Length == 0
            ? new ElementDiagnostic(1, 1, "The formula could not be read.")
            : new ElementDiagnostic(1, 1, char.ToUpper(clean[0], CultureInfo.InvariantCulture) + clean[1..]);
    }

    [GeneratedRegex(@"command or predefined TeXFormula: '([A-Za-z]+)'")]
    private static partial Regex UnknownCommandRegex();

    [GeneratedRegex("environment name for the \\\\begin command: \"([^\"]+)\"")]
    private static partial Regex UnknownEnvironmentRegex();
}
