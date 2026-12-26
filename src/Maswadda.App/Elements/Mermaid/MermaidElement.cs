using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.CanvasLayer;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Mermaid: diagram source with a live preview rendered offline by the bundled mermaid.min.js.</summary>
public sealed class MermaidElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Mermaid;
    public override string DisplayName => "Mermaid";
    public override IReadOnlyList<string> OtherNames => ["diagram", "flowchart", "chart", "gantt", "مخطط", "رسم بياني"];
    public override string Description => "Diagram from text (flowchart, sequence, class, state, gantt…) with a live offline preview and templates";
    public override string BadgeColor => "#DB2777";
    public override string IconKey => "IconElementMermaid";
    public override ElementCategory Category => ElementCategory.Structure;
    public override int SliderOrder => 20;
    public override Size DefaultSize => new(460, 340);
    public override ElementCapabilities Capabilities => ElementCapabilities.None;
    public override string? ResourceDictionaryPath => "Elements/Mermaid/MermaidElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => MermaidElementCore.Load(storedText);

    /// <summary>Split: the empty source to type in, next to where the diagram comes.</summary>
    protected override string? CreateInitialContent() =>
        new MermaidElementCore(new MermaidElementData { Source = string.Empty, ViewMode = MermaidViewMode.Split }).Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new MermaidElementViewModel(this, model, services);
}

/// <summary>
/// Mermaid element: source editor, Preview / Split / Source views, templates, quick validation and Mermaid's own render
/// errors with line and column. The preview is rendered by <see cref="MermaidRenderService"/> (WebView2 + bundled script)
/// a moment after typing stops, and registered with <see cref="CardSnapshotRegistry"/> for a crisp PNG export.
/// </summary>
public sealed class MermaidElementViewModel : CoreElementViewModel<MermaidElementCore>
{
    private static readonly TimeSpan RenderDelay = TimeSpan.FromMilliseconds(450);

    private Func<string, bool, double, CancellationToken, Task<MermaidRenderResult>>? _render;
    private string _source = string.Empty;
    private string? _previousSource;
    private ImageSource? _previewImage;
    private double _previewWidth;
    private double _previewHeight;
    private bool _isRendering;
    private string? _renderError;
    private int? _errorLine;
    private int? _errorColumn;
    private IReadOnlyList<ElementDiagnostic> _diagnostics = [];
    private int _renderVersion;
    private bool _loading;

    public MermaidElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        Action<Exception> onError = ex => Notifications.ReportCrash("Mermaid", ex);
        SetViewModeCommand = new AsyncRelayCommand<string>(SetViewModeAsync, onError: onError);
        ToggleSourcePreviewCommand = new AsyncRelayCommand(() => SetViewModeAsync(ViewMode == MermaidViewMode.Preview ? nameof(MermaidViewMode.Source) : nameof(MermaidViewMode.Preview)), onError: onError);
        ApplyTemplateCommand = new AsyncRelayCommand<object>(ApplyTemplateAsync, onError: onError);
        UndoTemplateCommand = new AsyncRelayCommand(UndoTemplateAsync, () => _previousSource is not null, onError);
        RenderNowCommand = new RelayCommand(() => RequestRender(immediate: true, evenIfHidden: true), onError: onError);
        PropertyChanged += OnSelfPropertyChanged;
    }

    /// <summary>Preview, Split or Source (parameter: the mode name).</summary>
    public ICommand SetViewModeCommand { get; }

    public ICommand ToggleSourcePreviewCommand { get; }

    /// <summary>Replaces the source with a starter diagram (parameter: a <see cref="MermaidTemplate"/> or its name).</summary>
    public ICommand ApplyTemplateCommand { get; }

    public ICommand UndoTemplateCommand { get; }

    public ICommand RenderNowCommand { get; }

    private MermaidElementCore Mermaid => ElementCore;

    public IReadOnlyList<MermaidTemplate> Templates => MermaidElementCore.Templates;

    /// <summary>The diagram source in the editor (saved on focus loss; the preview follows a moment after typing stops).</summary>
    public string Source
    {
        get => _source;
        set
        {
            if (SetProperty(ref _source, value ?? string.Empty))
            {
                Validate();
                if (!_loading)
                {
                    RequestRender();
                }
            }
        }
    }

    /// <summary>A template picked in the body's Templates box (applies it, then resets).</summary>
    public MermaidTemplate? SelectedTemplate
    {
        get => null;
        set
        {
            if (value is not null)
            {
                ApplyTemplateCommand.Execute(value);
            }

            OnPropertyChanged();
        }
    }

    public MermaidViewMode ViewMode => Mermaid.ViewMode;

    public bool IsSourceVisible => ViewMode != MermaidViewMode.Preview;

    public bool IsPreviewVisible => ViewMode != MermaidViewMode.Source;

    public bool IsPreviewMode => ViewMode == MermaidViewMode.Preview;

    public bool IsSplitMode => ViewMode == MermaidViewMode.Split;

    public bool IsSourceMode => ViewMode == MermaidViewMode.Source;

    public string DiagramType => Mermaid.DetectDiagramType() ?? "diagram";

    public ImageSource? PreviewImage
    {
        get => _previewImage;
        private set
        {
            if (SetProperty(ref _previewImage, value))
            {
                OnPropertyChanged(nameof(HasPreview));
            }
        }
    }

    public bool HasPreview => _previewImage is not null;

    private bool IsEmptySource => string.IsNullOrWhiteSpace(_source);

    /// <summary>What stands where the diagram comes.</summary>
    public string PreviewHint => IsEmptySource && !IsSourceVisible ? "Type the diagram in Split or Source, or pick one under Templates." : "The diagram appears here once it renders.";

    /// <summary>Natural size of the rendered diagram (device-independent pixels).</summary>
    public double PreviewWidth
    {
        get => _previewWidth;
        private set => SetProperty(ref _previewWidth, value);
    }

    public double PreviewHeight
    {
        get => _previewHeight;
        private set => SetProperty(ref _previewHeight, value);
    }

    public bool IsRendering
    {
        get => _isRendering;
        private set => SetProperty(ref _isRendering, value);
    }

    /// <summary>Mermaid's render error (or why the preview is unavailable); null after a successful render.</summary>
    public string? RenderError
    {
        get => _renderError;
        private set
        {
            if (SetProperty(ref _renderError, value))
            {
                NotifyProblems();
            }
        }
    }

    public int? ErrorLine
    {
        get => _errorLine;
        private set => SetProperty(ref _errorLine, value);
    }

    public int? ErrorColumn
    {
        get => _errorColumn;
        private set => SetProperty(ref _errorColumn, value);
    }

    /// <summary>Quick checks before rendering (empty source, unknown diagram type).</summary>
    public IReadOnlyList<ElementDiagnostic> Diagnostics
    {
        get => _diagnostics;
        private set
        {
            _diagnostics = value;
            OnPropertyChanged();
            NotifyProblems();
        }
    }

    /// <summary>The problem shown under the diagram: the render error first, then validation, with its line and column.</summary>
    public string? ProblemText
    {
        get
        {
            if (_renderError is not null)
            {
                string where = _errorLine is { } line ? _errorColumn is { } column ? $"Line {line}, column {column}: " : $"Line {line}: " : string.Empty;
                return where + FirstLine(_renderError);
            }

            ElementDiagnostic? first = _diagnostics.FirstOrDefault();
            return first is null ? null : $"Line {first.Line}, column {first.Column}: {first.Message}";
        }
    }

    public bool HasProblem => ProblemText is not null;

    public bool ProblemIsWarning => _renderError is null && _diagnostics.All(d => d.Severity == ElementDiagnosticSeverity.Warning);

    public bool CanUndoTemplate => _previousSource is not null;

    /// <summary>True when the preview should use Mermaid's dark theme (dark card background or dark app theme).</summary>
    public bool IsDarkPreview
    {
        get
        {
            if (ColorValue.TryParse(BackgroundColor, out ColorValue background))
            {
                return background.RelativeLuminance() < 0.4;
            }

            return System.Windows.Application.Current?.TryFindResource("SurfaceBrush") is SolidColorBrush surface &&
                   new ColorValue(surface.Color.R, surface.Color.G, surface.Color.B).RelativeLuminance() < 0.4;
        }
    }

    /// <summary>Uses <paramref name="render"/> instead of the app's renderer (tests, hosts without WebView2).</summary>
    public void UseRenderer(Func<string, bool, double, CancellationToken, Task<MermaidRenderResult>> render)
    {
        _render = render ?? throw new ArgumentNullException(nameof(render));
    }

    /// <summary>Applies a reply posted by the preview page (rendered size, or an error with line/column).</summary>
    public void ApplyRenderMessage(string? json) => Apply(new MermaidRenderResult(null, 0, 0, MermaidElementCore.ParseRenderMessage(json)));

    /// <summary>Renders the current source now and shows the result.</summary>
    public async Task RenderAsync(CancellationToken ct = default)
    {
        if (IsEmptySource)
        {
            _renderVersion++;
            PreviewImage = null;
            RenderError = null;
            ErrorLine = null;
            ErrorColumn = null;
            IsRendering = false;
            return;
        }

        Func<string, bool, double, CancellationToken, Task<MermaidRenderResult>>? render = ResolveRenderer();
        if (render is null)
        {
            RenderError = "The Mermaid preview is not available here.";
            ErrorLine = null;
            ErrorColumn = null;
            return;
        }

        int version = ++_renderVersion;
        IsRendering = true;
        try
        {
            MermaidRenderResult result = await render(Filled(_source), IsDarkPreview, 2, ct);
            if (version == _renderVersion)
            {
                Apply(result);
            }
        }
        finally
        {
            if (version == _renderVersion)
            {
                IsRendering = false;
            }
        }
    }

    /// <summary>A high-resolution picture of the diagram for the board's PNG export (null when it cannot render).</summary>
    public async Task<ImageSource?> CaptureExportImageAsync(CancellationToken ct)
    {
        if (IsSourceMode || ResolveRenderer() is not { } render || string.IsNullOrWhiteSpace(_source))
        {
            return null;
        }

        MermaidRenderResult result = await render(Filled(_source), IsDarkPreview, 3, ct);
        return result.Image;
    }

    /// <summary>Loaded or changed from outside (undo, refresh): show the stored source and render it.</summary>
    protected override void OnCoreReloaded()
    {
        _loading = true;
        try
        {
            Source = Mermaid.Source;
        }
        finally
        {
            _loading = false;
        }

        NotifyViewMode();
        RequestRender(immediate: true);
    }

    protected override void OnVariablesChanged()
    {
        Validate();
        RequestRender();
    }

    protected override void WriteElementData()
    {
        Mermaid.SetSource(_source);
        base.WriteElementData();
        OnPropertyChanged(nameof(DiagramType));
    }

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.preview", "Quick Preview", context.Board.PreviewPrimaryCommand);
    }

    public override bool CanFormat => true;

    protected override TidyResult Tidy(string text) => TidyCore(MermaidElementCore.Load(text), text, core =>
    {
        core.SetSource(ContentTidy.Mermaid(core.Source));
        return null;
    });

    protected override string ContentName => "its diagram";

    /// <summary>The chosen view stays.</summary>
    protected override string? EmptyContent => new MermaidElementCore(Mermaid.Data with { Source = string.Empty }).Save();

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add(new ActionDescriptor("mermaid.view", "Mermaid View")
        {
            Group = ActionGroups.Element,
            Order = 0,
            Placement = Everywhere,
            Children =
            [
                Child("mermaid.view.preview", "Preview", SetViewModeCommand, nameof(MermaidViewMode.Preview), IsPreviewMode),
                Child("mermaid.view.split", "Source + Preview", SetViewModeCommand, nameof(MermaidViewMode.Split), IsSplitMode),
                Child("mermaid.view.source", "Source", SetViewModeCommand, nameof(MermaidViewMode.Source), IsSourceMode)
            ]
        });
        actions.Add(new ActionDescriptor("mermaid.templates", "Insert Template")
        {
            Group = ActionGroups.Element,
            Order = 10,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            ToolTip = "Replace the source with a starter diagram (Undo template restores it)",
            Children = Templates.Select(t => new ActionDescriptor($"mermaid.template.{t.Name.ToLowerInvariant().Replace(' ', '-')}", t.Name, ApplyTemplateCommand, t)).ToList()
        });
        actions.Add("mermaid.render", "Render Again", RenderNowCommand, ActionGroups.Element, 20, ActionPlacement.ContextMenu);
    }

    protected override void OnDisposing()
    {
        PropertyChanged -= OnSelfPropertyChanged;
        _renderVersion++;
        base.OnDisposing();
    }

    private void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackgroundColor))
        {
            RequestRender(immediate: true);
        }
    }

    private Func<string, bool, double, CancellationToken, Task<MermaidRenderResult>>? ResolveRenderer()
    {
        if (_render is not null)
        {
            return _render;
        }

        MermaidRenderService? service = GetAppService<MermaidRenderService>();
        return service is null ? null : service.RenderAsync;
    }

    private async void RequestRender(bool immediate = false, bool evenIfHidden = false)
    {
        // A diagram that somebody else wrote is stored in the Source view, so that it runs only after a click on Preview.
        if (IsDisposed || (IsSourceMode && !evenIfHidden))
        {
            return;
        }

        int version = ++_renderVersion;
        try
        {
            if (!immediate)
            {
                await Task.Delay(RenderDelay);
            }

            if (version == _renderVersion && !IsDisposed)
            {
                await DeliveryBus.RunOnUiAsync(async () => await RenderAsync());
            }
        }
        catch (Exception ex)
        {
            Logger.LogMermaidFailure(ex);
        }
    }

    private void Apply(MermaidRenderResult result)
    {
        MermaidRenderMessage message = result.Message;
        if (message.Kind == MermaidRenderMessageKind.Rendered)
        {
            if (result.Image is not null)
            {
                PreviewImage = result.Image;
            }

            PreviewWidth = result.Width > 0 ? result.Width : message.Width;
            PreviewHeight = result.Height > 0 ? result.Height : message.Height;
            RenderError = null;
            ErrorLine = null;
            ErrorColumn = null;
            return;
        }

        ErrorLine = message.Line;
        ErrorColumn = message.Column;
        RenderError = message.Message ?? "The diagram could not be rendered.";
    }

    private async Task SetViewModeAsync(string? mode)
    {
        if (!Enum.TryParse(mode, ignoreCase: true, out MermaidViewMode parsed) || parsed == Mermaid.ViewMode)
        {
            return;
        }

        Mermaid.SetViewMode(parsed);
        NotifyViewMode();
        if (parsed != MermaidViewMode.Source)
        {
            RequestRender(immediate: true);
        }

        await PersistAsync();
    }

    private async Task ApplyTemplateAsync(object? parameter)
    {
        MermaidTemplate? template = parameter switch
        {
            MermaidTemplate t => t,
            string name => Templates.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)),
            _ => null
        };

        if (template is null || string.Equals(template.Source, _source, StringComparison.Ordinal))
        {
            return;
        }

        _previousSource = _source;
        Source = template.Source;
        NotifyUndo();
        await PersistAsync();
    }

    private async Task UndoTemplateAsync()
    {
        if (_previousSource is null)
        {
            return;
        }

        Source = _previousSource;
        _previousSource = null;
        NotifyUndo();
        await PersistAsync();
    }

    /// <summary>A card without a diagram yet has no mistake to show.</summary>
    private void Validate()
    {
        Diagnostics = IsEmptySource ? [] : new MermaidElementCore(new MermaidElementData { Source = Filled(_source) }).Validate();
        OnPropertyChanged(nameof(PreviewHint));
    }

    private void NotifyViewMode()
    {
        OnPropertyChanged(nameof(ViewMode));
        OnPropertyChanged(nameof(IsSourceVisible));
        OnPropertyChanged(nameof(IsPreviewVisible));
        OnPropertyChanged(nameof(IsPreviewMode));
        OnPropertyChanged(nameof(IsSplitMode));
        OnPropertyChanged(nameof(IsSourceMode));
        OnPropertyChanged(nameof(DiagramType));
        OnPropertyChanged(nameof(PreviewHint));
    }

    private void NotifyProblems()
    {
        OnPropertyChanged(nameof(ProblemText));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(ProblemIsWarning));
    }

    private void NotifyUndo()
    {
        OnPropertyChanged(nameof(CanUndoTemplate));
        (UndoTemplateCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    private static string FirstLine(string text)
    {
        string trimmed = text.Trim();
        int newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].TrimEnd('\r', ':');
    }
}

/// <summary>Registers the Mermaid preview image with <see cref="CardSnapshotRegistry"/> while it is loaded (PNG export).</summary>
public static class MermaidPreviewBehaviors
{
    public static readonly DependencyProperty RegisterSnapshotProperty = DependencyProperty.RegisterAttached(
        "RegisterSnapshot", typeof(bool), typeof(MermaidPreviewBehaviors), new PropertyMetadata(false, OnRegisterSnapshotChanged));

    private static readonly DependencyProperty RegistrationProperty = DependencyProperty.RegisterAttached(
        "Registration", typeof(IDisposable), typeof(MermaidPreviewBehaviors), new PropertyMetadata(null));

    public static bool GetRegisterSnapshot(DependencyObject d) => (bool)d.GetValue(RegisterSnapshotProperty);

    public static void SetRegisterSnapshot(DependencyObject d, bool value) => d.SetValue(RegisterSnapshotProperty, value);

    private static void OnRegisterSnapshotChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.Loaded -= OnLoaded;
        element.Unloaded -= OnUnloaded;
        if (e.NewValue is true)
        {
            element.Loaded += OnLoaded;
            element.Unloaded += OnUnloaded;
            if (element.IsLoaded)
            {
                Register(element);
            }
        }
        else
        {
            Unregister(element);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Register((FrameworkElement)sender);

    private static void OnUnloaded(object sender, RoutedEventArgs e) => Unregister((FrameworkElement)sender);

    private static void Register(FrameworkElement element)
    {
        Unregister(element);
        element.SetValue(RegistrationProperty, CardSnapshotRegistry.Register(element, async ct =>
            element.DataContext is MermaidElementViewModel vm ? await vm.CaptureExportImageAsync(ct) : null));
    }

    private static void Unregister(FrameworkElement element)
    {
        if (element.GetValue(RegistrationProperty) is IDisposable registration)
        {
            registration.Dispose();
            element.ClearValue(RegistrationProperty);
        }
    }
}

internal static class MermaidLogging
{
    public static void LogMermaidFailure(this Microsoft.Extensions.Logging.ILogger logger, Exception ex) =>
        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, ex, "Mermaid preview render failed.");
}
