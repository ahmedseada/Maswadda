using System.Text.RegularExpressions;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Code block with a language, a line-number gutter and syntax checking. Also hosts migrated Markdown cards.</summary>
public sealed class CodeElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Code;
    /// <summary>The same element for somebody who looks for Markdown: its cards start as Markdown. The registry does not list it.</summary>
    public static readonly CodeElementDefinition Markdown = new() { _language = CodeLanguages.Markdown };

    private string? _language;

    public override string DisplayName => _language is null ? "Code" : "Markdown";
    public override IReadOnlyList<string> OtherNames => ["snippet", "source", "script", .. MarkdownNames, "كود", "برمجة"];
    public override string Description => _language is null
        ? "Code in any language, which the card finds by itself, with line numbers and a check. Also Markdown and Jinja templates"
        : "Formatted text: headings, lists, tables and task boxes. Double-click it to edit";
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
        string title = _language is null ? "Code Snippet" : DisplayName;
        string language = _language ?? context.Board.DefaultCodeLanguage;
        bool isAuto = string.Equals(language, CodeLanguages.Auto, StringComparison.OrdinalIgnoreCase);
        return isAuto
            ? context.Board.RunAsOneStepAsync($"Add {DisplayName} “{title}”", async () =>
            {
                CanvasItemViewModel? added = await AddAsync(CodeLanguages.PlainText);
                if (added is CodeElementViewModel code)
                {
                    await code.ChooseLanguageAsync(CodeLanguages.Auto);
                }

                return added;
            })
            : AddAsync(language);

        Task<CanvasItemViewModel?> AddAsync(string stored) => context.Board.CreateElementAtAsync(
            Type,
            origin.X,
            origin.Y,
            title: title,
            codeLanguage: stored,
            fontFamily: CodeLanguages.IsMarkdown(stored) ? null : "Consolas",
            size: DefaultSize);
    }

    /// <summary>"markdown", "md" and "ماركداون" ask for a Markdown card.</summary>
    public override ElementDefinition SearchedAs(string word) =>
        word.Length > 1 && MarkdownNames.Any(n => n.StartsWith(word, StringComparison.OrdinalIgnoreCase)) ? Markdown : this;

    private static readonly string[] MarkdownNames = ["markdown", "md", "ماركداون"];
}

/// <summary>
/// Code element: language (column <c>code_language</c>; on Auto the card keeps finding it, see <see cref="AutoCodeLanguage"/>),
/// per-card line numbers, a syntax check for the languages that have one (C# via Roslyn, JSON, YAML, light checks for
/// Python and JavaScript/TypeScript), "Repair JSON" on JSON cards, a Jinja "Template mode" that renders into a linked
/// output card, and for Markdown cards the formatted text, with the source while it is edited.
/// </summary>
public sealed partial class CodeElementViewModel : CanvasItemViewModel
{
    /// <summary>Common-metadata key holding the id of the card a Jinja template renders into.</summary>
    public const string TemplateOutputKey = "templateOutput";

    private string? _codeLanguage;
    private bool? _showCodeLineNumbersOverride;
    private bool _boardShowCodeLineNumbers = true;
    private string? _syntaxStatusText;
    private bool _isSyntaxValid = true;
    private string? _syntaxSuggestedUsingsText;
    private string? _syntaxDetailsText;
    private bool _showMarkdownSource;
    private int _findRound;
    private bool _isFoundLanguageUnsaved;
    private string? _lookedAt; // the text whose language is known

    public CodeElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ChooseLanguageCommand = new AsyncRelayCommand<string>(ChooseLanguageAsync, onError: ex => Notifications.ReportCrash("Set Code Language", ex));
        CheckSyntaxCommand = BoardCommand(b => b.VerifyPrimaryCodeSyntaxCommand);
        RepairJsonCommand = new AsyncRelayCommand(RepairJsonAsync, () => IsJson, ex => Notifications.ReportCrash("Repair JSON", ex));
        RenderTemplateCommand = new AsyncRelayCommand(RenderTemplateAsync, () => IsJinja, ex => Notifications.ReportCrash("Render Template", ex));
        InsertTemplateExampleCommand = new AsyncRelayCommand(InsertTemplateExampleAsync, () => IsJinja, ex => Notifications.ReportCrash("Insert Template Example", ex));
        ToggleTemplateModeCommand = new AsyncRelayCommand(ToggleTemplateModeAsync, onError: ex => Notifications.ReportCrash("Template Mode", ex));
        ToggleMarkdownSourceCommand = new AsyncRelayCommand<object>(p => ToggleMarkdownSourceAsync(inPopup: p is true), onError: ex => Notifications.ReportCrash("Edit Markdown", ex));
    }

    /// <summary>Takes what was picked or typed in the language list (<see cref="ChooseLanguageAsync"/>).</summary>
    public ICommand ChooseLanguageCommand { get; }

    /// <summary>Runs the check of this card's language.</summary>
    public ICommand CheckSyntaxCommand { get; }

    /// <summary>JSON cards: repairs the JSON (trailing commas, quotes, comments…) after the user approves the preview.</summary>
    public ICommand RepairJsonCommand { get; }

    /// <summary>Jinja cards: renders the template with the connected cards into the linked output card.</summary>
    public ICommand RenderTemplateCommand { get; }

    public ICommand InsertTemplateExampleCommand { get; }

    /// <summary>Turns the Jinja Template mode on (language "jinja") or off (back to "markdown").</summary>
    public ICommand ToggleTemplateModeCommand { get; }

    /// <summary>"Edit" and "Preview" of a Markdown card; the parameter says whether it is the one in the popup.</summary>
    public ICommand ToggleMarkdownSourceCommand { get; }

    public string? CodeLanguage
    {
        get => _codeLanguage;
        set
        {
            if (SetProperty(ref _codeLanguage, value))
            {
                OnPropertyChanged(nameof(EffectiveCodeLanguage));
                OnPropertyChanged(nameof(IsMarkdown));
                OnPropertyChanged(nameof(IsJson));
                OnPropertyChanged(nameof(IsJinja));
                OnPropertyChanged(nameof(LanguageText));
                OnPropertyChanged(nameof(CheckLanguage));
                OnPropertyChanged(nameof(CanCheckSyntax));
                OnPropertyChanged(nameof(LanguageName));
                OnPropertyChanged(nameof(TypingHint));
                OnPropertyChanged(nameof(CheckSyntaxToolTip));
                OnPropertyChanged(nameof(ShowJinjaEmptyState));
                OnPropertyChanged(nameof(ShowRepairJsonHint));
                ((AsyncRelayCommand)RepairJsonCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)RenderTemplateCommand).NotifyCanExecuteChanged();
                ((AsyncRelayCommand)InsertTemplateExampleCommand).NotifyCanExecuteChanged();
                ClearSyntaxDiagnostics();
                ForgetFormat();
            }
        }
    }

    public string EffectiveCodeLanguage => string.IsNullOrWhiteSpace(_codeLanguage) ? CodeLanguages.Default : _codeLanguage.Trim();

    /// <summary>The card's language as people write it ("C#").</summary>
    public string LanguageName => CodeLanguages.NameOf(EffectiveCodeLanguage);

    public string TypingHint => IsMarkdown ? "Type or paste Markdown" : "Type or paste code";

    // ---------------------------------------------------------------- Auto

    /// <summary>What the language list offers; any other language can be typed.</summary>
    public static IReadOnlyList<string> LanguageChoices { get; } = [AutoName, .. CodeLanguages.All.Select(l => l.Name)];

    private const string AutoName = "Auto";

    /// <summary>The card finds its language from its text.</summary>
    public bool IsAutoLanguage => Model.CodeLanguage is { } language && Metadata.GetText(AutoCodeLanguage.MetadataName) == language;

    /// <summary>What the language list shows: "Python", "Auto: Python", or "Auto" while nothing was found.</summary>
    public string LanguageText =>
        !IsAutoLanguage ? CodeLanguages.NameOf(Model.CodeLanguage) : Model.CodeLanguage == CodeLanguages.PlainText ? AutoName : $"{AutoName}: {CodeLanguages.NameOf(Model.CodeLanguage)}";

    /// <summary>The last search for the language, for tests.</summary>
    public Task LanguageSearch { get; private set; } = Task.CompletedTask;

    /// <summary>Sets the language by its name or id and ends Auto; "Auto", or nothing, starts it.</summary>
    public async Task ChooseLanguageAsync(string? choice)
    {
        string name = (choice ?? string.Empty).Trim();
        if (string.Equals(name, LanguageText, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _findRound++;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (name.Length == 0 || string.Equals(name.Split(':')[0].TrimEnd(), AutoName, StringComparison.OrdinalIgnoreCase))
        {
            if (IsAutoLanguage)
            {
                return;
            }

            AutoCodeLanguage.Set(Model, AutoCodeLanguage.Find(TextContent, current: null), now);
        }
        else
        {
            Model.SetCodeLanguage(CodeLanguages.IdOf(name), now);
            Model.SetMetadata(Metadata.WithText(AutoCodeLanguage.MetadataName, null).ToJson(), now);
        }

        _isFoundLanguageUnsaved = false;
        ShowStoredLanguage();
        if (Host is not null)
        {
            await Host.SaveElementAsync(this);
        }
    }

    /// <summary>
    /// Finds the language of the text that is about to be saved, on an Auto card. True when the card has another language than
    /// the stored one, so that the whole card must be saved and not only its text.
    /// </summary>
    public bool FindLanguage()
    {
        if (!IsAutoLanguage)
        {
            return false;
        }

        _findRound++;
        bool changed = TakeFound(TextContent is { Length: > 0 } && ReferenceEquals(_lookedAt, TextContent) ? _codeLanguage! : AutoCodeLanguage.Find(TextContent, _codeLanguage)) || _isFoundLanguageUnsaved;
        _isFoundLanguageUnsaved = false;
        return changed;
    }

    /// <summary>While text comes in: once it pauses, off the UI thread.</summary>
    private async Task FindLanguageSoonAsync()
    {
        int round = ++_findRound;
        await Task.Delay(400);
        if (round != _findRound)
        {
            return;
        }

        string? text = TextContent;
        string? current = _codeLanguage;
        string found = await Task.Run(() => AutoCodeLanguage.Find(text, current));
        await DeliveryBus.RunOnUiAsync(async () =>
        {
            if (round != _findRound || !IsAutoLanguage)
            {
                return;
            }

            _lookedAt = text;
            if (!TakeFound(found))
            {
                return;
            }

            // Text that is still being typed is saved together with its language. Text that came from elsewhere is stored already.
            _isFoundLanguageUnsaved = !string.Equals(Model.TextContent ?? string.Empty, text ?? string.Empty, StringComparison.Ordinal);
            if (!_isFoundLanguageUnsaved && Host is not null)
            {
                await Host.SaveElementAsync(this);
            }
        });
    }

    private bool TakeFound(string found)
    {
        if (found == _codeLanguage)
        {
            return false;
        }

        AutoCodeLanguage.Set(Model, found, DateTimeOffset.UtcNow);
        ShowStoredLanguage();
        return true;
    }

    private void ShowStoredLanguage()
    {
        ApplyMetadata(CardMetadata.Parse(Model.Metadata));
        CodeLanguage = Model.CodeLanguage;
    }

    /// <summary>True for Markdown notes (language "markdown", including cards migrated from the old Markdown type).</summary>
    public bool IsMarkdown => !string.IsNullOrWhiteSpace(_codeLanguage) && CodeLanguages.IsMarkdown(_codeLanguage);

    /// <summary>True for JSON cards ("Repair JSON").</summary>
    public bool IsJson => CodeLanguages.IsJson(_codeLanguage);

    /// <summary>True in the Jinja Template mode (language "jinja").</summary>
    public bool IsJinja => CodeLanguages.IsJinja(_codeLanguage);

    // ---------------------------------------------------------------- syntax check per language (D21)

    public CodeCheckLanguage CheckLanguage => CodeLanguages.CheckerFor(_codeLanguage);

    /// <summary>False for an empty card and for languages without a checker (the button hides).</summary>
    public bool CanCheckSyntax => CheckLanguage != CodeCheckLanguage.None && !string.IsNullOrWhiteSpace(TextContent);

    public string CheckSyntaxToolTip => CheckLanguage switch
    {
        CodeCheckLanguage.CSharp => "Check C# syntax and missing usings (Roslyn)",
        CodeCheckLanguage.Json => "Parse the JSON and point at the first error",
        CodeCheckLanguage.Yaml => "Parse the YAML and point at the first error",
        CodeCheckLanguage.Python => "Light Python check: brackets, strings, block colons and indentation",
        CodeCheckLanguage.JavaScript => $"Light {LanguageName} check: brackets, strings, comments, template literals",
        _ => "No syntax check for this language"
    };

    /// <summary>
    /// Runs the check of this card's language and shows the result on the card; null when the language has no check
    /// or the C# verifier is unavailable.
    /// </summary>
    public async Task<CodeSyntaxCheckResult?> RunSyntaxCheckAsync(ICodeSyntaxVerifierPort? csharpVerifier)
    {
        string code = TextContent ?? string.Empty;
        string language = EffectiveCodeLanguage;
        CodeSyntaxCheckResult? result = await Task.Run(() => CodeLanguages.CheckerFor(language) == CodeCheckLanguage.CSharp
            ? csharpVerifier?.VerifyCSharpSyntax(code)
            : LightSyntaxChecker.Check(language, code));

        // The code may have changed meanwhile; then the result says nothing about it.
        if (result is not null && code == (TextContent ?? string.Empty) && language == EffectiveCodeLanguage)
        {
            SetSyntaxDiagnostics(result);
        }

        return result;
    }

    // ---------------------------------------------------------------- line numbers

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
        _ => "Line #: Default (Settings)"
    };

    /// <summary>One number per logical line (the gutter itself is laid out by <see cref="CodeGutter"/> to follow wrapping).</summary>
    public string CodeLineNumbersText => CodeGutterLayout.Build(TextContent);

    // ---------------------------------------------------------------- diagnostics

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
        private set
        {
            if (SetProperty(ref _isSyntaxValid, value))
            {
                OnPropertyChanged(nameof(ShowRepairJsonHint));
            }
        }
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

    /// <summary>The problems found, one per line ("✖ Line 3, col 7: …").</summary>
    public string? SyntaxDetailsText
    {
        get => _syntaxDetailsText;
        private set
        {
            if (SetProperty(ref _syntaxDetailsText, value))
            {
                OnPropertyChanged(nameof(HasSyntaxDetails));
            }
        }
    }

    public bool HasSyntaxDetails => !string.IsNullOrWhiteSpace(SyntaxDetailsText);

    /// <summary>A failed JSON check offers "Repair JSON" next to the errors.</summary>
    public bool ShowRepairJsonHint => IsJson && !IsSyntaxValid;

    public void SetSyntaxDiagnostics(CodeSyntaxCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        IsSyntaxValid = result.IsValid;
        SyntaxStatusText = result.Summary;
        SyntaxSuggestedUsingsText = result.SuggestedUsings.Count > 0 ? "Suggested: " + string.Join(" ", result.SuggestedUsings) : null;
        SyntaxDetailsText = result.Diagnostics.Count > 1 ? LightSyntaxChecker.FormatDiagnostics(result.Diagnostics) : null;
    }

    public void ClearSyntaxDiagnostics()
    {
        SyntaxStatusText = null;
        SyntaxSuggestedUsingsText = null;
        SyntaxDetailsText = null;
        IsSyntaxValid = true;
    }

    // ---------------------------------------------------------------- Markdown: formatted, or its source

    /// <summary>
    /// The popup's editor is in use. The card on the pad has <see cref="CanvasItemViewModel.IsEditing"/> for its own editor, so that
    /// the two never take the keyboard from each other. A Markdown card shows its source while the editor is in use.
    /// </summary>
    public bool ShowMarkdownSource
    {
        get => _showMarkdownSource;
        set => SetProperty(ref _showMarkdownSource, value && !IsHeld);
    }

    /// <summary>The keyboard is in the card's editor, or in the popup's.</summary>
    internal void OnEditorFocused(bool inPopup)
    {
        if (inPopup)
        {
            ShowMarkdownSource = true;
        }
        else
        {
            IsEditing = true;
        }
    }

    private Task ToggleMarkdownSourceAsync(bool inPopup)
    {
        if (inPopup ? ShowMarkdownSource : IsEditing)
        {
            return CommitEditsAsync();
        }

        OnEditorFocused(inPopup);
        return Task.CompletedTask;
    }

    public override Task CommitEditsAsync()
    {
        ShowMarkdownSource = false;
        return base.CommitEditsAsync();
    }

    /// <summary>A double-click on formatted Markdown edits it.</summary>
    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context) =>
        IsMarkdown ? new ActionDescriptor("card.edit", "Edit", context.Board.EditPrimaryCommand) : base.GetPrimaryAction(context);

    // ---------------------------------------------------------------- Jinja template mode

    /// <summary>The Template mode's empty state: an example and the variables.</summary>
    public bool ShowJinjaEmptyState => IsJinja && string.IsNullOrWhiteSpace(TextContent);

    /// <summary>The variables a template can use, for the tooltip of the Render button.</summary>
    public string TemplateVariablesHelp =>
        "Renders with the cards connected to this one:\n" + string.Join('\n', TemplateContextBuilder.VariableHelp.Select(v => "• " + v));

    /// <summary>The card this template renders into, when one was created.</summary>
    public Guid? TemplateOutputId => Guid.TryParse(Metadata.GetText(TemplateOutputKey), out Guid id) ? id : null;

    // ---------------------------------------------------------------- overrides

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
        OnPropertyChanged(nameof(ShowJinjaEmptyState));
        OnPropertyChanged(nameof(CanCheckSyntax));
        CompareWithFileSoon();
        if (IsAutoLanguage)
        {
            LanguageSearch = FindLanguageSoonAsync();
        }

        if (HasSyntaxDiagnostics)
        {
            ClearSyntaxDiagnostics();
        }
    }

    public override bool CanFormat => true;

    protected override bool FormatsWithProgram => CodeToolFormatter.Knows(_codeLanguage) && !string.IsNullOrWhiteSpace(TextContent) && GetAppService<CodeToolFormatter>() is not null;

    protected override async Task<TidyResult> TidyAsync(string text, CancellationToken ct)
    {
        string language = CodeLanguages.Normalize(_codeLanguage);
        if (string.IsNullOrWhiteSpace(text))
        {
            return new TidyResult(text);
        }

        if (IsMarkdown || language is "text" or "plaintext" or "txt")
        {
            bool isMarkdown = IsMarkdown;
            return await Task.Run(() => new TidyResult(ContentTidy.Note(text, keepHardBreaks: isMarkdown)), ct);
        }

        if (language is "diff" or "patch")
        {
            return new TidyResult(text, "Spaces mean something in a patch, so it stays as it is.");
        }

        if (language == "json")
        {
            TidyResult json = await Task.Run(() => ContentTidy.Json(text), ct);
            return json.Text is null ? json with { Note = json.Note + " “Repair JSON” in the card's menu can mend many of these." } : json;
        }

        if (language is "xml" or "html" or "htm" or "xhtml" or "xaml" or "svg" or "csproj" or "props" or "targets" or "config")
        {
            return await Task.Run(() => ContentTidy.Xml(text, isHtml: language is "html" or "htm" or "xhtml"), ct);
        }

        if (FormatsWithProgram)
        {
            if (CheckLanguage == CodeCheckLanguage.CSharp && GetAppService<ICodeSyntaxVerifierPort>() is { } verifier &&
                await Task.Run(() => verifier.VerifyCSharpSyntax(HiddenVariables().Replace(text, "v")), ct) is { IsValid: false } check)
            {
                return TidyResult.Broken($"The code has a mistake, so it was not formatted. {check.Summary}. “Check” shows where.");
            }

            (TidyResult formatted, bool isMissing) = await GetAppService<CodeToolFormatter>()!.FormatAsync(text, language, ct);
            if (!isMissing)
            {
                return formatted;
            }
        }

        string why = CodeToolFormatter.ToolName(_codeLanguage) is { } tool
            ? $"To format {LanguageName}, {tool} must be installed on this computer. Without it"
            : $"Maswadda has no formatter for {LanguageName}, so";
        return new TidyResult(await Task.Run(() => ContentTidy.LineEnds(text), ct), $"{why} only spaces at line ends and empty lines around the code are tidied.");
    }

    [GeneratedRegex(@"\{\{[^{}\r\n]*\}\}")]
    private static partial Regex HiddenVariables();

    protected override string ContentName => "its code";

    /// <summary>A cleared card on Auto stays on it and forgets the language of the old text.</summary>
    protected override void ResetContent(DateTimeOffset now)
    {
        bool isAuto = IsAutoLanguage;
        base.ResetContent(now);
        if (isAuto)
        {
            AutoCodeLanguage.Set(Model, CodeLanguages.PlainText, now);
        }
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        BoardViewModel b = context.Board;
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;

        actions.Add(new ActionDescriptor("code.lineNumbers", "Code Line Numbers")
        {
            ShortLabel = "Line #",
            ToolTip = "Line numbers for this card (the default is in Settings › Elements)",
            Group = ActionGroups.Element,
            Order = 0,
            Placement = ActionPlacement.Popover | ActionPlacement.CommandPalette,
            Children =
            [
                Child("code.lineNumbers.inherit", "Default (Settings)", b.SetPrimaryCodeLineNumbersOverrideCommand, "Inherit", ShowCodeLineNumbersOverride is null),
                Child("code.lineNumbers.show", "Always Show", b.SetPrimaryCodeLineNumbersOverrideCommand, "Show", ShowCodeLineNumbersOverride == true),
                Child("code.lineNumbers.hide", "Always Hide", b.SetPrimaryCodeLineNumbersOverrideCommand, "Hide", ShowCodeLineNumbersOverride == false)
            ]
        });
        if (PiecesOf(TextContent) is not null)
        {
            actions.Add("code.copyFilled", "Copy with Variables Filled In", new RelayCommand(CopyWithVariables, onError: ex => Notifications.ReportCrash("Copy Code", ex)),
                ActionGroups.Element, 9, Everywhere, iconKey: "IconPaste", toolTip: "Copies the code with the values of your variables in it. Secret variables stay {{name}}");
        }

        if (CanCheckSyntax)
        {
            actions.Add("code.verifySyntax", $"Check {LanguageName} Syntax", b.VerifyPrimaryCodeSyntaxCommand, ActionGroups.Element, 10, Everywhere,
                toolTip: CheckSyntaxToolTip);
        }

        if (IsJson)
        {
            actions.Add("code.repairJson", "Repair JSON", RepairJsonCommand, ActionGroups.Element, 11, Everywhere,
                toolTip: b.JsonRepair is null
                    ? "JSON repair is not available in this build"
                    : "Fix trailing commas, quotes, comments and unquoted keys; you see the result before it replaces the text");
        }

        actions.Add(new ActionDescriptor("code.templateMode", "Jinja Template Mode", ToggleTemplateModeCommand)
        {
            Group = ActionGroups.Element,
            Order = 20,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            IsChecked = IsJinja,
            ToolTip = "Write a Jinja template that renders the connected cards into a linked output card"
        });
        if (IsJinja)
        {
            actions.Add("code.renderTemplate", "Render Template", RenderTemplateCommand, ActionGroups.Element, 21, Everywhere,
                toolTip: TemplateVariablesHelp);
        }

        ContributeFileActions(actions);
        actions.Add("ai.fim", "Fill-in-the-Middle Complete", b.FimCompletePrimaryCommand, ActionGroups.Ai, 10, Everywhere,
            shortcut: "Ctrl+Space", toolTip: "Neighbor-aware Fill-in-the-Middle", requiresAi: true);
    }

    protected override void OnMetadataChanged()
    {
        OnPropertyChanged(nameof(TemplateOutputId));
        OnPropertyChanged(nameof(LanguageText));
        CompareWithFileSoon();
    }

    protected override void OnDisposing()
    {
        _findRound++;
        _compareRound++;
        base.OnDisposing();
    }

    private void CopyWithVariables()
    {
        if (GetAppService<IClipboardPort>() is { } clipboard)
        {
            clipboard.SetText(Filled(TextContent));
            Notifications.Publish("Copied", "Code copied with the variables filled in.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    // ---------------------------------------------------------------- commands

    private Task ToggleTemplateModeAsync() => ChooseLanguageAsync(IsJinja ? "markdown" : "jinja");

    /// <summary>Repairs the card's JSON through G's repair port; the user sees the result and approves it first.</summary>
    public async Task RepairJsonAsync()
    {
        if (Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        if (board.JsonRepair is not { } repair)
        {
            Notifications.Publish("Repair JSON", "JSON repair is not available in this build.", ToastSeverity.Info);
            return;
        }

        string original = TextContent ?? string.Empty;
        JsonRepairOutcome outcome = repair.Repair(original, indent: true);
        if (!outcome.IsValid)
        {
            SetSyntaxDiagnostics(LightSyntaxChecker.CheckJson(original));
            Notifications.Publish("Repair JSON", $"This JSON could not be repaired: {outcome.Error ?? "unknown problem"}", ToastSeverity.Warning);
            return;
        }

        if (string.Equals(outcome.Text, original, StringComparison.Ordinal))
        {
            SetSyntaxDiagnostics(LightSyntaxChecker.CheckJson(original));
            Notifications.Publish("Repair JSON", "The JSON is already valid; nothing to repair.", ToastSeverity.Success);
            return;
        }

        string preview = outcome.Text.Length > 600 ? outcome.Text[..600] + "\n…" : outcome.Text;
        string what = outcome.WasRepaired ? "The repaired JSON" : "The formatted JSON";
        bool approved = await board.ConfirmChangeAsync(
            "Repair JSON",
            $"{what} will replace this card's text:\n\n{preview}",
            confirmLabel: "Replace Text");
        if (!approved)
        {
            return;
        }

        TextContent = outcome.Text;
        if (Host is not null)
        {
            await Host.CommitElementEditAsync(this);
        }

        SetSyntaxDiagnostics(LightSyntaxChecker.CheckJson(outcome.Text));
    }

    private async Task InsertTemplateExampleAsync()
    {
        if (!string.IsNullOrWhiteSpace(TextContent))
        {
            return;
        }

        TextContent = TemplateContextBuilder.MeetingMinutesExample;
        if (Host is not null)
        {
            await Host.CommitElementEditAsync(this);
        }
    }

    /// <summary>
    /// Renders this Jinja template with the cards connected to it (TemplateContextBuilder variables) into its linked
    /// output card, creating and connecting a Markdown card to the right the first time.
    /// </summary>
    public async Task RenderTemplateAsync()
    {
        if (Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        if (board.TemplateRenderer is not { } renderer)
        {
            Notifications.Publish("Render Template", "Template rendering is not available in this build.", ToastSeverity.Info);
            return;
        }

        string template = TextContent ?? string.Empty;
        TemplateRenderOutcome valid = renderer.Validate(template);
        if (!valid.Succeeded)
        {
            ShowTemplateError(valid.Error);
            return;
        }

        CanvasItemViewModel? output = TemplateOutputId is { } outputId ? board.Items.FirstOrDefault(i => i.Id == outputId) : null;
        List<TemplateSourceCard> sources = board.Connections
            .Select(c => c.Source.Id == Id ? c.Target : c.Target.Id == Id ? c.Source : null)
            .OfType<CanvasItemViewModel>()
            .Where(card => card.Id != output?.Id)
            .Distinct()
            .Select(ToTemplateSource)
            .ToList();

        IReadOnlyDictionary<string, object?> variables = TemplateContextBuilder.Build(Title, board.BoardTitle, sources, DateTimeOffset.Now);
        TemplateRenderOutcome rendered = renderer.Render(template, variables);
        if (!rendered.Succeeded)
        {
            ShowTemplateError(rendered.Error);
            return;
        }

        if (output is not null)
        {
            output.TextContent = rendered.Output;
            await board.SaveItemTextAsync(output);
        }
        else
        {
            var size = new System.Windows.Size(Math.Max(Width, 320), Math.Max(Height, 240));
            System.Windows.Point at = board.FreeSpot(X + Width + 48, Y, size.Width, size.Height);
            output = await board.RunAsOneStepAsync($"Render “{Title}”", async () =>
            {
                CanvasItemViewModel? added = await board.CreateElementAtAsync(
                    CanvasItemType.Code,
                    at.X,
                    at.Y,
                    title: $"{Title} (rendered)",
                    textContent: rendered.Output,
                    codeLanguage: "markdown",
                    enterEditMode: false,
                    size: size);
                if (added is not null)
                {
                    await board.ConnectCardsAsync(this, added, "rendered");
                    await UpdateMetadataAsync(m => m.WithText(TemplateOutputKey, added.Id.ToString("D")));
                }

                return added;
            });
            if (output is null)
            {
                return;
            }

            Host?.SelectElement(this);
        }

        IsSyntaxValid = true;
        SyntaxStatusText = $"Rendered {sources.Count} connected card{(sources.Count == 1 ? string.Empty : "s")} into \"{output.Title}\".";
        SyntaxDetailsText = null;
    }

    private void ShowTemplateError(string? error)
    {
        IsSyntaxValid = false;
        SyntaxStatusText = $"Template error: {error ?? "the template could not be rendered."}";
        SyntaxDetailsText = null;
        Notifications.Publish("Render Template", SyntaxStatusText, ToastSeverity.Warning);
    }

    /// <summary>What a template sees of a connected card (cards kept out of AI context, such as Secret, give only their title).</summary>
    private static TemplateSourceCard ToTemplateSource(CanvasItemViewModel card)
    {
        string text = card.AiContextText is null ? string.Empty : card.ToPlainText();
        string type = card.ItemType.ToString();
        return card switch
        {
            TaskListElementViewModel tasks => new TemplateSourceCard(card.Title, type, text, card.IsTask, card.IsTaskDone,
                Tasks: tasks.Rows.Select(r => new TemplateTaskItem(r.Text, r.IsChecked)).ToList()),
            TreeViewElementViewModel tree => new TemplateSourceCard(card.Title, type, text, card.IsTask, card.IsTaskDone,
                Items: tree.Nodes.Select(n => new string(' ', n.Depth * 2) + n.Text).ToList()),
            StructuredListElementViewModel list => new TemplateSourceCard(card.Title, type, text, card.IsTask, card.IsTaskDone,
                Items: list.Rows.Select(r => r.Text).ToList()),
            LinkElementViewModel link => new TemplateSourceCard(card.Title, type, text, card.IsTask, card.IsTaskDone, Url: link.Url),
            CodeElementViewModel code => new TemplateSourceCard(card.Title, type, text, card.IsTask, card.IsTaskDone, Language: code.EffectiveCodeLanguage),
            _ => new TemplateSourceCard(card.Title, type, text, card.IsTask, card.IsTaskDone)
        };
    }
}
