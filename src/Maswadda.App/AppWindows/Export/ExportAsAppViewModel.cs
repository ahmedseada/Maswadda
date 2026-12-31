using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.AppExport;
using Maswadda.Application.Services;

namespace Maswadda.App.AppWindows.Export;

/// <summary>A card in the dialog's lists.</summary>
public sealed record ExportLine(string Card, string Why)
{
    public FlowDirection Direction => ScriptDriftGuard.IsPrimarilyArabic(Card) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

/// <summary>What the dialog asks the rest of the app for.</summary>
/// <param name="PlanAsync">Reads what would go along.</param>
/// <param name="ExportAsync">Writes it and says what it made.</param>
/// <param name="FirstFolder">The folder offered at first.</param>
/// <param name="PickFolder">Null when the user did not choose one.</param>
/// <param name="Show">Shows a folder in Explorer.</param>
public sealed record ExportServices(
    Func<CancellationToken, Task<ExportPlan>> PlanAsync, Func<ExportPlan, ExportChoice, IProgress<double>, CancellationToken, Task<MadeApp>> ExportAsync,
    string FirstFolder, Func<string?> PickFolder, Action<string> Show, Action<Exception> OnError);

/// <summary>"Export as App…": a name, a place, small or complete, and what stays here. Nothing is written before the click.</summary>
public sealed class ExportAsAppViewModel : ObservableObject
{
    private readonly ExportServices _services;
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _exporting;
    private ExportPlan? _plan;
    private string _name;
    private string _folder = string.Empty;
    private string? _problem;
    private MadeApp? _made;
    private bool _isComplete;
    private bool _withSecretValues;
    private bool _isLoading = true;
    private bool _isExporting;
    private double _progress;

    public ExportAsAppViewModel(string name, bool isCard, ExportServices services)
    {
        _name = name ?? string.Empty;
        IsCard = isCard;
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ExportCommand = new AsyncRelayCommand(ExportAsync, () => _plan is { Problem: null } && !IsExporting && !IsDone && !string.IsNullOrWhiteSpace(Name) && Folder.Length > 0, Fail);
        CancelCommand = new RelayCommand(Cancel);
        BrowseCommand = new RelayCommand(() => Folder = _services.PickFolder() ?? Folder);
        ShowCommand = new RelayCommand(() =>
        {
            if (MadeFolder is { } made)
            {
                _services.Show(made);
            }
        });
    }

    public event EventHandler? CloseRequested;

    public bool IsCard { get; }

    public string Title => IsCard ? "Export this card as an app" : "Export this pad as an app";

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                Problem = _plan?.Problem;
                OnPropertyChanged(nameof(NameDirection));
                ExportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public FlowDirection NameDirection => ScriptDriftGuard.IsPrimarilyArabic(Name) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string Folder
    {
        get => _folder;
        set
        {
            if (SetProperty(ref _folder, (value ?? string.Empty).Trim().Trim('"')))
            {
                Problem = _plan?.Problem;
                ExportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>With .NET, so that it works on any PC of the same kind.</summary>
    public bool IsComplete
    {
        get => _isComplete;
        set
        {
            if (SetProperty(ref _isComplete, value))
            {
                OnPropertyChanged(nameof(IsSmall));
            }
        }
    }

    public bool IsSmall
    {
        get => !IsComplete;
        set => IsComplete = !value;
    }

    /// <summary>This Maswadda has its own .NET inside, so that every copy of it is complete.</summary>
    public bool OffersSmall => _plan?.Program.NeedsDotNet == true;

    public bool OffersComplete => _plan is { Program: { DotNetProblem: null, Problem: null } };

    public string? CompleteProblem => _plan?.Program.DotNetProblem;

    public string SmallSize => Size(complete: false);

    public string CompleteSize => Size(complete: true);

    public IReadOnlyList<ExportLine> LeftOut => [.. (_plan?.Pad.LeftOut ?? []).Select(n => new ExportLine(n.Card, n.Why))];

    public IReadOnlyList<ExportLine> WithLess => [.. (_plan?.Pad.WithLess ?? []).Select(n => new ExportLine(n.Card, n.Why))];

    public bool HasLeftOut => LeftOut.Count > 0;

    public bool HasWithLess => WithLess.Count > 0;

    /// <summary>"3 files go along as they are, 12 MB."</summary>
    public string? FilesText => _plan is { Pad.Files.Count: > 0 and var count } plan ? $"{Many(count, "file goes", "files go")} along unchanged, {AiGuidance.FormatBytes(plan.FileBytes - plan.Deployed.MostBytes)}." : null;

    /// <summary>What goes along of a Deploy card, and that nobody took the passwords out of it.</summary>
    public string? DeployedText => _plan is not { Deployed: { Versions.Count: > 0 } deployed } ? null
        : $"The published files go along as one zip file for each deployed app: {Many(deployed.Files, "file", "files")}, {AiGuidance.FormatBytes(deployed.Bytes)} before packing. Deploy unpacks them. " + (deployed.Secrets.Count == 0
            ? "Settings files in them can hold passwords: give the app only to people who may see them."
            : $"Settings in them look like passwords or keys: {Named(deployed.Secrets)}. Give the app only to people who may see them.");

    /// <summary>What was made of the published files; null when there are none.</summary>
    public string? PackedText => _made is { PackedBytes: > 0 } made && _plan is { Deployed: var deployed }
        ? $"It takes {AiGuidance.FormatBytes(made.Bytes)}. The {Many(deployed.Files, "published file is", "published files are")} in {Many(deployed.Versions.Count, "zip file", "zip files")}, {AiGuidance.FormatBytes(made.PackedBytes)} instead of {AiGuidance.FormatBytes(deployed.Bytes)}." : null;

    /// <summary>Settings in the folders of the published files, which were found while they were packed.</summary>
    public string? FoundText => _made is { Secrets: { Count: > 0 } names } ? $"More settings in it look like passwords or keys: {Named(names)}. Give the app only to people who may see them." : null;

    /// <summary>The environment variables of a Deploy card, by name.</summary>
    public string? VariablesText => _plan is { Variables.Names: { Count: > 0 } names }
        ? $"Environment variables go along as suggestions, with this PC's values and its name: {string.Join(", ", names)}." : null;

    public bool HasSecretVariables => _plan is { Variables.Secrets.Count: > 0 };

    public string? SecretVariablesText => _plan is { Variables.Secrets: { Count: > 0 } names }
        ? $"Secret environment variables: {string.Join(", ", names)}. Without the tick only their names go along. With it, whoever has the app's files can read the values." : null;

    /// <summary>Off until the user ticks it.</summary>
    public bool WithSecretValues
    {
        get => _withSecretValues;
        set => SetProperty(ref _withSecretValues, value);
    }

    public string? AdministratorText => _plan?.AsksForAdministrator == true ? "Windows asks for an administrator when this app starts, because its Deploy card manages IIS." : null;

    public string? GapsText => _plan is { Pad.Gaps: > 0 and var gaps }
        ? $"In {Many(gaps, "place", "places")} a key, a folder of this PC or your name is replaced by “{ExportText.Gap}”." : null;

    public string? SecretsText => _plan is { Pad.SecretVariables: { Count: > 0 } names } ? $"Secret variables stay here, only their names are seen: {string.Join(", ", names)}." : null;

    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsReady));
            }
        }
    }

    /// <summary>The choices are shown.</summary>
    public bool IsReady => !IsLoading && _plan is { Problem: null } && !IsDone;

    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value))
            {
                OnPropertyChanged(nameof(IsEditable));
                OnPropertyChanged(nameof(CancelLabel));
                ExportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsEditable => !IsExporting;

    public double Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    /// <summary>The new app's folder.</summary>
    public string? MadeFolder => Made?.Folder;

    private MadeApp? Made
    {
        get => _made;
        set
        {
            if (SetProperty(ref _made, value))
            {
                OnPropertyChanged(nameof(MadeFolder));
                OnPropertyChanged(nameof(PackedText));
                OnPropertyChanged(nameof(FoundText));
                OnPropertyChanged(nameof(IsDone));
                OnPropertyChanged(nameof(IsReady));
                OnPropertyChanged(nameof(CancelLabel));
                ExportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsDone => MadeFolder is not null;

    public string CancelLabel => IsDone ? "Close" : "Cancel";

    public AsyncRelayCommand ExportCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand BrowseCommand { get; }

    public ICommand ShowCommand { get; }

    /// <summary>Fills the dialog, before it is shown when the reading is quick.</summary>
    public async Task LoadAsync()
    {
        try
        {
            Folder = _services.FirstFolder;
            _plan = await _services.PlanAsync(_closed.Token);
            Problem = _plan.Problem;
            IsComplete = !_plan.Program.NeedsDotNet;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Fail(ex);
        }

        IsLoading = false;
        OnPropertyChanged(string.Empty);
        ExportCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The window is closed: an export that runs stops and leaves nothing.</summary>
    public void Close()
    {
        _closed.Cancel();
        _exporting?.Cancel();
    }

    private string Size(bool complete) => _plan is null ? string.Empty : (_plan.Deployed.WillBePacked ? "up to " : string.Empty) + AiGuidance.FormatBytes(_plan.BytesFor(complete));

    private static string Named(IReadOnlyList<string> names) => string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" and {names.Count - 5} more" : string.Empty);

    private static string Many(int count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";

    private void Cancel()
    {
        if (IsExporting)
        {
            _exporting?.Cancel();
        }
        else
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task ExportAsync()
    {
        Problem = null;
        Progress = 0;
        IsExporting = true;
        using var exporting = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _exporting = exporting;
        try
        {
            Made = await _services.ExportAsync(_plan!, new ExportChoice(Name.Trim(), Folder, IsComplete, HasSecretVariables && WithSecretValues), new Progress<double>(p => Progress = p), exporting.Token);
        }
        catch (OperationCanceledException) when (exporting.IsCancellationRequested)
        {
            Problem = "Cancelled. Nothing was written.";
        }
        finally
        {
            _exporting = null;
            IsExporting = false;
        }
    }

    private void Fail(Exception ex)
    {
        Problem = ex.Message;
        if (ex is not ExportException)
        {
            _services.OnError(ex);
        }
    }
}
