using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using DataFormat = Maswadda.Application.Elements.DataFormat;

namespace Maswadda.App.Elements;

/// <summary>JSON / YAML viewer: collapsible tree, filter, errors with line and column, pretty / minify, JSON ⇄ YAML, Repair.</summary>
public sealed class DataViewerElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.DataViewer;
    public override string DisplayName => "Data Viewer";
    public override IReadOnlyList<string> OtherNames => ["json", "yaml", "بيانات"];
    public override string Description => "JSON / YAML viewer: collapsible tree, filter, errors with line and column, pretty / minify, JSON ⇄ YAML";
    public override string BadgeText => "DATA";
    public override string BadgeColor => "#0284C7";
    public override string IconKey => "IconElementDataViewer";
    public override ElementCategory Category => ElementCategory.Data;
    public override int SliderOrder => 10;
    public override Size DefaultSize => new(380, 330);
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override string? ResourceDictionaryPath => "Elements/DataViewer/DataViewerElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => DataViewerElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new DataViewerElementCore(new DataViewerElementData { ShowSource = true }).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new DataViewerElementViewModel(this, model, services);
}

/// <summary>One visible row of the data tree.</summary>
public sealed class DataTreeRowViewModel
{
    public DataTreeRowViewModel(DataTreeRow row)
    {
        Row = row ?? throw new ArgumentNullException(nameof(row));
    }

    public DataTreeRow Row { get; }

    public string Path => Row.Node.Path;

    public string Label => Row.Node.Label;

    public DataNodeKind Kind => Row.Node.Kind;

    public bool IsContainer => Row.Node.IsContainer;

    public bool CanToggle => Row.Node.HasChildren;

    public bool IsExpanded => Row.IsExpanded;

    public bool IsMatch => Row.IsMatch;

    public string Glyph => !CanToggle ? string.Empty : IsExpanded ? "▾" : "▸";

    public Thickness Indent => new(Row.Depth * 14, 0, 0, 0);

    /// <summary>Scalar value, or "{3}" / "[5]" for containers.</summary>
    public string Value => IsContainer
        ? (Kind == DataNodeKind.Array ? $"[{Row.Node.Children.Count}]" : $"{{{Row.Node.Children.Count}}}")
        : Row.Node.ValuePreview;

    public string ToolTip => $"{Path} ({Row.Node.TypeLabel})";
}

/// <summary>DataViewer view model: the core's tree, filter, source editing, rewrites and JSON repair (G's IJsonRepairPort).</summary>
public sealed class DataViewerElementViewModel : CoreElementViewModel<DataViewerElementCore>
{
    private IReadOnlyList<DataTreeRowViewModel> _rows = [];
    private string? _repairPreview;
    private string? _repairSummary;

    public DataViewerElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        ToggleRowCommand = CoreCommand<DataTreeRowViewModel>((core, row) => core.ToggleCollapsed(row.Path), "Fold Data Node");
        CollapseAllCommand = CoreCommand(core => core.CollapseAll(), "Collapse All", () => IsValid);
        ExpandAllCommand = CoreCommand(core => core.ExpandAll(), "Expand All", () => IsValid);
        MinifyCommand = new AsyncRelayCommand(() => RewriteAsync(core => core.Minify(), "Minified"), () => IsValid, ex => Notifications.ReportCrash("Minify", ex));
        ConvertCommand = new AsyncRelayCommand(
            () => RewriteAsync(core => core.ConvertTo(core.Format == DataFormat.Json ? DataFormat.Yaml : DataFormat.Json), "Converted"),
            () => IsValid,
            ex => Notifications.ReportCrash("Convert JSON / YAML", ex));
        ToggleSourceCommand = CoreCommand(core => core.ShowSource = !core.ShowSource, "Show Source");
        SetFormatCommand = new AsyncRelayCommand<string>(SetFormatAsync, onError: ex => Notifications.ReportCrash("Read As", ex));
        RepairCommand = new RelayCommand(PreviewRepair, () => CanRepair, ex => Notifications.ReportCrash("Repair JSON", ex));
        ApplyRepairCommand = new AsyncRelayCommand(ApplyRepairAsync, () => HasRepairPreview, ex => Notifications.ReportCrash("Repair JSON", ex));
        DiscardRepairCommand = new RelayCommand(() => SetRepairPreview(null, null), onError: ex => Notifications.ReportCrash("Repair JSON", ex));
        ClearFilterCommand = new RelayCommand(() => Filter = null, onError: ex => Notifications.ReportCrash("Clear Filter", ex));
    }

    public ICommand ToggleRowCommand { get; }
    public ICommand CollapseAllCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand MinifyCommand { get; }
    public ICommand ConvertCommand { get; }
    public ICommand ToggleSourceCommand { get; }

    /// <summary>"json" / "yaml": how the source is read (no rewrite).</summary>
    public ICommand SetFormatCommand { get; }

    /// <summary>Shows the repaired JSON as a preview (nothing changes until Apply).</summary>
    public ICommand RepairCommand { get; }
    public ICommand ApplyRepairCommand { get; }
    public ICommand DiscardRepairCommand { get; }
    public ICommand ClearFilterCommand { get; }

    /// <summary>The document text (the source editor); every change re-parses at once.</summary>
    public string Source
    {
        get => ElementCore.Source;
        set
        {
            if (value == ElementCore.Source)
            {
                return;
            }

            ElementCore.Source = value ?? string.Empty;
            SetRepairPreview(null, null);
            OnParseChanged(rebuildRows: !ShowSource);
            OnPropertyChanged();
        }
    }

    /// <summary>Tree filter (keys, values and paths, case-insensitive); matches stay visible with their ancestors.</summary>
    public string? Filter
    {
        get => ElementCore.Filter;
        set
        {
            if (string.Equals(value ?? string.Empty, ElementCore.Filter ?? string.Empty, StringComparison.Ordinal))
            {
                return;
            }

            ElementCore.Filter = value;
            RebuildRows();
            Notify(nameof(Filter), nameof(HasFilter), nameof(FilterSummary));
        }
    }

    public bool HasFilter => !string.IsNullOrWhiteSpace(ElementCore.Filter);

    public string FilterSummary
    {
        get
        {
            if (!HasFilter || !IsValid)
            {
                return string.Empty;
            }

            int matches = ElementCore.Search().MatchCount;
            return matches == 1 ? "1 match" : $"{matches} matches";
        }
    }

    public DataFormat Format => ElementCore.Format;

    public bool IsJson => ElementCore.Format == DataFormat.Json;

    public bool IsYaml => ElementCore.Format == DataFormat.Yaml;

    public string FormatLabel => IsYaml ? "YAML" : "JSON";

    public string ConvertLabel => IsYaml ? "To JSON" : "To YAML";

    public bool ShowSource => ElementCore.ShowSource;

    public bool ShowTree => !ElementCore.ShowSource;

    public string ToggleSourceLabel => ShowSource ? "Tree" : "Source";

    public IReadOnlyList<DataTreeRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public bool IsValid => ElementCore.Parse().IsValid;

    public bool IsEmptyDocument => ElementCore.Parse().IsEmpty;

    public bool HasError => ElementCore.Parse().Error is not null;

    /// <summary>Why the tree is not there.</summary>
    public string NothingText => IsEmptyDocument ? "Nothing here yet: choose Source and paste JSON or YAML." : "Nothing to show: fix the error below, or choose Source.";

    /// <summary>"Line 3, column 7: …" for an invalid document.</summary>
    public string? ErrorText => ElementCore.Parse().Error?.ToString();

    public int? ErrorLine => ElementCore.Parse().Error?.Line;

    public int? ErrorColumn => ElementCore.Parse().Error?.Column;

    /// <summary>"Valid JSON · 12 values" (plus the parser's note, e.g. multi-document YAML).</summary>
    public string StatusText
    {
        get
        {
            DataParseResult parsed = ElementCore.Parse();
            if (parsed.IsEmpty)
            {
                return "Empty: paste JSON or YAML in Source.";
            }

            if (parsed.Root is null)
            {
                return $"Invalid {FormatLabel}";
            }

            int count = DataTree.Descendants(parsed.Root).Count();
            string status = $"Valid {FormatLabel} · {count} {(count == 1 ? "value" : "values")}";
            return string.IsNullOrWhiteSpace(parsed.Note) ? status : $"{status} · {parsed.Note}";
        }
    }

    /// <summary>True when JSON fails to parse and the JSON repair service is available.</summary>
    public bool CanRepair => IsJson && HasError && GetAppService<IJsonRepairPort>() is not null;

    public string? RepairPreview => _repairPreview;

    public string? RepairSummary => _repairSummary;

    public bool HasRepairPreview => _repairPreview is not null;

    protected override void OnCoreReloaded()
    {
        SetRepairPreview(null, null);
        OnParseChanged(rebuildRows: true);
        Notify(nameof(Source), nameof(Filter), nameof(HasFilter), nameof(FilterSummary), nameof(Format), nameof(IsJson), nameof(IsYaml),
            nameof(FormatLabel), nameof(ConvertLabel), nameof(ShowSource), nameof(ShowTree), nameof(ToggleSourceLabel));
    }

    public override bool CanFormat => true;

    protected override TidyResult Tidy(string text)
    {
        DataViewerElementCore core = DataViewerElementCore.Load(text);
        TidyResult source = core.Tidy();
        return source.Text is null ? source : source with { Text = source.Text == DataViewerElementCore.Load(text).Source ? text : core.Save() };
    }

    protected override string ContentName => "its document";

    protected override bool HasOwnContent => !string.IsNullOrWhiteSpace(Source);

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Menus = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("data.toggleSource", ShowSource ? "Show Tree" : "Show Source", ToggleSourceCommand)
        {
            Group = ActionGroups.Element, Order = 0, Placement = Menus, ToolTip = "Switch between the collapsible tree and the source text"
        });
        actions.Add(new ActionDescriptor("card.format", "Pretty Print", FormatContentCommand)
        {
            Group = ActionGroups.Element, Order = 10, Placement = Menus, IsEnabled = HasFormat, Shortcut = ShortcutCatalog.KeysOf(ShortcutCatalog.Format), ToolTip = FormatToolTip
        });
        actions.Add(new ActionDescriptor("data.minify", "Minify", MinifyCommand) { Group = ActionGroups.Element, Order = 20, Placement = Menus, IsEnabled = IsValid, ToolTip = IsValid ? "One-line JSON / flow YAML" : "Fix the error first" });
        actions.Add(new ActionDescriptor("data.convert", IsYaml ? "Convert to JSON" : "Convert to YAML", ConvertCommand) { Group = ActionGroups.Element, Order = 30, Placement = Menus, IsEnabled = IsValid, ToolTip = IsValid ? "Rewrite the document in the other format" : "Fix the error first" });
        actions.Add(new ActionDescriptor("data.collapseAll", "Collapse All", CollapseAllCommand) { Group = ActionGroups.Element, Order = 40, Placement = Menus, IsEnabled = IsValid });
        actions.Add(new ActionDescriptor("data.expandAll", "Expand All", ExpandAllCommand) { Group = ActionGroups.Element, Order = 50, Placement = Menus, IsEnabled = IsValid });
        if (CanRepair)
        {
            actions.Add(new ActionDescriptor("data.repair", "Repair JSON…", RepairCommand)
            {
                Group = ActionGroups.Element, Order = 60, Placement = Menus,
                ToolTip = "Fix trailing commas, single quotes, comments, unquoted keys and truncation; you see the result before it is applied"
            });
        }
    }

    private void OnParseChanged(bool rebuildRows)
    {
        if (rebuildRows)
        {
            RebuildRows();
        }

        Notify(nameof(IsValid), nameof(IsEmptyDocument), nameof(NothingText), nameof(HasError), nameof(ErrorText), nameof(ErrorLine), nameof(ErrorColumn),
            nameof(StatusText), nameof(CanRepair), nameof(FilterSummary));
        RaiseCanExecute(CollapseAllCommand, ExpandAllCommand, MinifyCommand, ConvertCommand, RepairCommand);
    }

    private void RebuildRows() => Rows = ElementCore.GetRows().Select(r => new DataTreeRowViewModel(r)).ToList();

    private async Task RewriteAsync(Func<DataViewerElementCore, bool> rewrite, string done)
    {
        if (!rewrite(ElementCore))
        {
            Notifications.Publish(Definition.DisplayName, $"{FormatLabel} has an error: {ErrorText}", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        OnCoreReloaded();
        await PersistAsync();
        Notifications.Publish(Definition.DisplayName, $"{done} ({FormatLabel}).", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private Task SetFormatAsync(string? format)
    {
        DataFormat target = string.Equals(format, "yaml", StringComparison.OrdinalIgnoreCase) ? DataFormat.Yaml : DataFormat.Json;
        return target == ElementCore.Format ? Task.CompletedTask : ApplyAsync(core => core.Format = target);
    }

    private void PreviewRepair()
    {
        if (GetAppService<IJsonRepairPort>() is not { } repair)
        {
            return;
        }

        JsonRepairOutcome outcome = repair.Repair(ElementCore.Source, indent: true);
        if (!outcome.IsValid)
        {
            SetRepairPreview(null, null);
            Notifications.Publish("Repair JSON", outcome.Error ?? "This JSON could not be repaired automatically.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        SetRepairPreview(outcome.Text, outcome.WasRepaired ? "Repaired JSON preview: apply it to replace the source, or discard." : "The JSON is already valid.");
    }

    private async Task ApplyRepairAsync()
    {
        string? repaired = _repairPreview;
        if (repaired is null)
        {
            return;
        }

        await ApplyAsync(core =>
        {
            core.Format = DataFormat.Json;
            core.Source = repaired;
        });
        Notifications.Publish("Repair JSON", "The repaired JSON replaced the source.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private void SetRepairPreview(string? text, string? summary)
    {
        if (_repairPreview == text && _repairSummary == summary)
        {
            return;
        }

        _repairPreview = text;
        _repairSummary = summary;
        Notify(nameof(RepairPreview), nameof(RepairSummary), nameof(HasRepairPreview));
        RaiseCanExecute(ApplyRepairCommand);
    }
}
