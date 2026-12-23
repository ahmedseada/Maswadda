using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Code block with a language, a line-number gutter and syntax checking. Also hosts migrated Markdown cards.</summary>
public sealed class CodeElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Code;
    public override string DisplayName => "Code";
    public override string Description => "Code block with language, line gutter and syntax check (language \"markdown\" for Markdown notes)";
    public override string IconKey => "IconCode";
    public override ElementCategory Category => ElementCategory.Text;
    public override int SliderOrder => 10;

    public override ElementCapabilities Capabilities =>
        ElementCapabilities.TextFormatting | ElementCapabilities.EditableText | ElementCapabilities.LineNumbers;

    public override string? ResourceDictionaryPath => "Elements/Code/CodeElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new CodeElementViewModel(this, model, services);

    public override Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        System.Windows.Point origin = context.TopLeftFor(DefaultSize);

        // Settings > Elements "Default code language"; the C# sample only makes sense for C#.
        string language = context.Board.DefaultCodeLanguage;
        return context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: "Code Snippet",
            textContent: string.Equals(language, "csharp", StringComparison.OrdinalIgnoreCase)
                ? "public int Add(int a, int b)\n{\n    return a + b;\n}"
                : string.Empty,
            codeLanguage: language,
            fontFamily: "Consolas",
            size: DefaultSize);
    }
}

/// <summary>Code element: language (column <c>code_language</c>), per-card line numbers and syntax diagnostics.</summary>
public sealed class CodeElementViewModel : CanvasItemViewModel
{
    private string? _codeLanguage;
    private bool? _showCodeLineNumbersOverride;
    private bool _boardShowCodeLineNumbers = true;
    private string? _syntaxStatusText;
    private bool _isSyntaxValid = true;
    private string? _syntaxSuggestedUsingsText;

    public CodeElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        CommitLanguageCommand = new AsyncRelayCommand(CommitLanguageAsync, onError: ex => Notifications.ReportCrash("Set Code Language", ex));
        CheckSyntaxCommand = BoardCommand(b => b.VerifyPrimaryCodeSyntaxCommand);
    }

    /// <summary>Persists the language typed in the body's "Lang" box (bound to its LostFocus).</summary>
    public ICommand CommitLanguageCommand { get; }

    /// <summary>Runs the syntax check for this card.</summary>
    public ICommand CheckSyntaxCommand { get; }

    public string? CodeLanguage
    {
        get => _codeLanguage;
        set
        {
            if (SetProperty(ref _codeLanguage, value))
            {
                OnPropertyChanged(nameof(EffectiveCodeLanguage));
                OnPropertyChanged(nameof(IsMarkdown));
            }
        }
    }

    public string EffectiveCodeLanguage => string.IsNullOrWhiteSpace(_codeLanguage) ? "csharp" : _codeLanguage;

    /// <summary>True for Markdown notes (language "markdown", including cards migrated from the old Markdown type).</summary>
    public bool IsMarkdown => string.Equals(_codeLanguage?.Trim(), LegacyElementMigration.MarkdownLanguage, StringComparison.OrdinalIgnoreCase)
        || string.Equals(_codeLanguage?.Trim(), "md", StringComparison.OrdinalIgnoreCase);

    public bool? ShowCodeLineNumbersOverride
    {
        get => _showCodeLineNumbersOverride;
        set
        {
            if (SetProperty(ref _showCodeLineNumbersOverride, value))
            {
                OnPropertyChanged(nameof(EffectiveShowCodeLineNumbers));
                OnPropertyChanged(nameof(CodeLineNumbersOverrideLabel));
            }
        }
    }

    public bool BoardShowCodeLineNumbers
    {
        get => _boardShowCodeLineNumbers;
        set
        {
            if (SetProperty(ref _boardShowCodeLineNumbers, value))
            {
                OnPropertyChanged(nameof(EffectiveShowCodeLineNumbers));
            }
        }
    }

    public bool EffectiveShowCodeLineNumbers => ShowCodeLineNumbersOverride ?? BoardShowCodeLineNumbers;

    public string CodeLineNumbersOverrideLabel => ShowCodeLineNumbersOverride switch
    {
        true => "Line #: On (Card)",
        false => "Line #: Off (Card)",
        _ => "Line #: Inherit Pad"
    };

    public string CodeLineNumbersText
    {
        get
        {
            string raw = TextContent ?? string.Empty;
            int lineCount = Math.Max(1, raw.Split('\n').Length);
            return string.Join('\n', Enumerable.Range(1, lineCount));
        }
    }

    public string? SyntaxStatusText
    {
        get => _syntaxStatusText;
        private set
        {
            if (SetProperty(ref _syntaxStatusText, value))
            {
                OnPropertyChanged(nameof(HasSyntaxDiagnostics));
            }
        }
    }

    public bool HasSyntaxDiagnostics => !string.IsNullOrWhiteSpace(SyntaxStatusText);

    public bool IsSyntaxValid
    {
        get => _isSyntaxValid;
        private set => SetProperty(ref _isSyntaxValid, value);
    }

    public string? SyntaxSuggestedUsingsText
    {
        get => _syntaxSuggestedUsingsText;
        private set
        {
            if (SetProperty(ref _syntaxSuggestedUsingsText, value))
            {
                OnPropertyChanged(nameof(HasSyntaxSuggestedUsings));
            }
        }
    }

    public bool HasSyntaxSuggestedUsings => !string.IsNullOrWhiteSpace(SyntaxSuggestedUsingsText);

    public void SetSyntaxDiagnostics(CodeSyntaxCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        IsSyntaxValid = result.IsValid;
        SyntaxStatusText = result.Summary;
        SyntaxSuggestedUsingsText = result.SuggestedUsings.Count > 0 ? "Suggested: " + string.Join(" ", result.SuggestedUsings) : null;
    }

    public void ClearSyntaxDiagnostics()
    {
        SyntaxStatusText = null;
        SyntaxSuggestedUsingsText = null;
        IsSyntaxValid = true;
    }

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        BoardShowCodeLineNumbers = settings.ShowCodeLineNumbers;
    }

    public override string ToMarkdown()
    {
        string code = TextContent ?? string.Empty;
        return MarkdownBlocks.Heading(Title) + (IsMarkdown ? code : MarkdownBlocks.Fence(code, EffectiveCodeLanguage));
    }

    protected override void LoadElementData()
    {
        CodeLanguage = Model.CodeLanguage;
        ShowCodeLineNumbersOverride = Model.ShowCodeLineNumbers;
        OnPropertyChanged(nameof(CodeLineNumbersText));
    }

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        OnPropertyChanged(nameof(CodeLineNumbersText));
        if (HasSyntaxDiagnostics)
        {
            ClearSyntaxDiagnostics();
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        BoardViewModel b = context.Board;
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        actions.Add(new ActionDescriptor("code.lineNumbers", "Code Line Numbers")
        {
            Group = ActionGroups.Element,
            Order = 0,
            Children =
            [
                Child("code.lineNumbers.inherit", "Inherit Pad Setting", b.SetPrimaryCodeLineNumbersOverrideCommand, "Inherit", ShowCodeLineNumbersOverride is null),
                Child("code.lineNumbers.show", "Always Show", b.SetPrimaryCodeLineNumbersOverrideCommand, "Show", ShowCodeLineNumbersOverride == true),
                Child("code.lineNumbers.hide", "Always Hide", b.SetPrimaryCodeLineNumbersOverrideCommand, "Hide", ShowCodeLineNumbersOverride == false)
            ]
        });
        actions.Add("code.lineNumbers.cycle", "Line #", b.SetPrimaryCodeLineNumbersOverrideCommand, ActionGroups.Element, 1, ActionPlacement.Popover,
            parameter: "cycle", toolTip: "Cycle Line Numbers Override (Inherit / Show / Hide)");

        actions.Add("code.verifySyntax", "Verify C# Syntax (Roslyn)", b.VerifyPrimaryCodeSyntaxCommand, ActionGroups.Ai, 0, Everywhere,
            toolTip: "Verify C# syntax & missing usings");
        actions.Add("ai.fim", "Fill-in-the-Middle Complete", b.FimCompletePrimaryCommand, ActionGroups.Ai, 10, Everywhere,
            shortcut: "Ctrl+Space", toolTip: "Neighbor-aware Fill-in-the-Middle", requiresAi: true);
        Validation.ValidationActions.Contribute(actions, this);
    }

    private async Task CommitLanguageAsync()
    {
        if (string.Equals(Model.CodeLanguage ?? string.Empty, (CodeLanguage ?? string.Empty).Trim(), StringComparison.Ordinal))
        {
            return;
        }

        Model.SetCodeLanguage(CodeLanguage, DateTimeOffset.UtcNow);
        CodeLanguage = Model.CodeLanguage;
        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }
    }
}
