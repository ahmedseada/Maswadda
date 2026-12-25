using Maswadda.App.Git;
using Maswadda.App.ViewModels;
using Maswadda.Application.Launcher.Tools;

namespace Maswadda.App.Launcher.Tools;

/// <param name="App">The Launcher app this program belongs to, or null.</param>
/// <param name="WhyKept">Why the program is never ended here, or null.</param>
public sealed record PortRow(PortUse Use, string? App, string? WhyKept)
{
    public string ProtocolText => Use.Protocol == PortProtocol.Tcp ? "TCP" : "UDP";

    public string AddressText => string.Join(", ", Use.Addresses);

    public string OwnerText => App ?? (WhyKept is null ? string.Empty : "Protected");

    internal string SearchText => $"{ProtocolText} {Use.Program.Name} {AddressText} {App}";

    public override string ToString() => $"Port {Use.Port} {ProtocolText}, {Use.Program.Name}, process {Use.Program.Id}{(OwnerText.Length > 0 ? $", {OwnerText}" : string.Empty)}";
}

/// <summary>The Ports window: what listens on this computer, and freeing a port after a question. Used on the UI thread.</summary>
public sealed class PortsViewModel : ObservableObject
{
    private readonly IListeningPortsPort _ports;
    private readonly Func<int, string?> _appOf;
    private IReadOnlyList<PortRow> _all = [];
    private IReadOnlyList<PortRow> _rows = [];
    private PortRow? _selected;
    private string _filter = string.Empty;
    private string? _statusText;
    private bool _statusIsBad;
    private bool _isBusy;
    private bool _hasRead;
    private GitQuestion? _question;

    /// <param name="appOf">Which Launcher app a process id belongs to; null for none.</param>
    public PortsViewModel(IListeningPortsPort ports, Func<int, string?> appOf)
    {
        _ports = ports ?? throw new ArgumentNullException(nameof(ports));
        _appOf = appOf ?? throw new ArgumentNullException(nameof(appOf));
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(), () => !IsBusy, Report);
        FreeCommand = new AsyncRelayCommand(FreeAsync, () => !IsBusy && Selected is { WhyKept: null }, Report);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand FreeCommand { get; }

    public IReadOnlyList<PortRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public PortRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedText));
                FreeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SelectedText => Selected is not { } row ? "Choose a line to free its port."
        : row.WhyKept ?? $"{row.Use.Program.Name}, process {row.Use.Program.Id}{(row.App is null ? string.Empty : $", app {row.App}")}";

    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? string.Empty))
            {
                ShowRows();
            }
        }
    }

    /// <summary>What the filter found, for example that a port is free. Null when there is nothing to say.</summary>
    public string? FilterText
    {
        get
        {
            if (!_hasRead)
            {
                return null;
            }

            int[] free = [.. PortRules.PortsIn(Filter).Where(p => _all.All(r => r.Use.Port != p))];
            return free.Length > 0 ? $"Nothing listens on {(free.Length == 1 ? "port" : "ports")} {string.Join(", ", free)}."
                : Rows.Count == 0 ? "Nothing fits this filter." : null;
        }
    }

    public string? StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool StatusIsBad
    {
        get => _statusIsBad;
        private set => SetProperty(ref _statusIsBad, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.NotifyCanExecuteChanged();
                FreeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public GitQuestion? Question
    {
        get => _question;
        private set => SetProperty(ref _question, value);
    }

    /// <summary>Reads the list again. With <paramref name="ports"/>, shows only these.</summary>
    public async Task OpenAsync(IReadOnlyCollection<int>? ports = null)
    {
        if (ports is { Count: > 0 })
        {
            Filter = string.Join(", ", ports);
        }

        if (!IsBusy)
        {
            Tell(null, isBad: false);
            await RefreshAsync();
        }
    }

    /// <summary>Answers an open question with no: the window closed.</summary>
    public void CancelQuestion() => Question?.Cancel.Execute(null);

    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            await ReadAsync();
        }
        catch (Exception ex)
        {
            Report(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ReadAsync()
    {
        IReadOnlyList<PortUse> uses = await Task.Run(_ports.Read);
        _all = [.. uses.Select(u => new PortRow(u, _appOf(u.Program.Id), PortRules.WhyKept(u.Program, Environment.ProcessId)))];
        _hasRead = true;
        ShowRows();
    }

    private void ShowRows()
    {
        PortRow? selected = Selected;
        Rows = [.. _all.Where(r => PortRules.Matches(Filter, r.Use.Port, r.SearchText))];
        Selected = Rows.FirstOrDefault(r => selected is not null && r.Use.Port == selected.Use.Port && r.Use.Protocol == selected.Use.Protocol && r.Use.Program == selected.Use.Program)
            ?? (Rows.Count == 1 ? Rows[0] : null);
        OnPropertyChanged(nameof(FilterText));
    }

    private async Task FreeAsync()
    {
        if (Selected is not { WhyKept: null } row)
        {
            return;
        }

        IsBusy = true;
        try
        {
            Tell(null, isBad: false);
            PortProgram program = row.Use.Program;
            EndCheck check = await Task.Run(() => _ports.Check(program));
            if (check.Refusal is { } refusal)
            {
                Tell(refusal, isBad: true);
                return;
            }

            if (!await AskAsync(QuestionText(row, check.Children)))
            {
                return;
            }

            string? problem = await Task.Run(() => _ports.End(program));
            await ReadAsync();
            PortRow? still = _all.FirstOrDefault(r => r.Use.Port == row.Use.Port && r.Use.Protocol == row.Use.Protocol);
            Tell(
                problem ?? (still is null ? $"Port {row.Use.Port} is free." : $"{program.Name} has ended, but {still.Use.Program.Name} (process {still.Use.Program.Id}) uses port {row.Use.Port} now."),
                isBad: problem is not null || still is not null);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private string QuestionText(PortRow row, IReadOnlyList<PortProgram> children)
    {
        PortProgram program = row.Use.Program;
        int[] ports = [.. _all.Where(r => r.Use.Program == program).Select(r => r.Use.Port).Distinct()];
        string app = row.App is null ? string.Empty : $" It belongs to the app {row.App}.";
        string ends = children.Count == 0 ? string.Empty
            : $"\nThese programs, which it started, end too: {string.Join(", ", children.Take(8).Select(c => $"{c.Name} ({c.Id})"))}{(children.Count > 8 ? $" and {children.Count - 8} more" : string.Empty)}.";
        return $"End {program.Name}, process {program.Id}? It uses {(ports.Length == 1 ? "port" : "ports")} {string.Join(", ", ports)}.{app}{ends}\nWork that is not saved in it is lost.";
    }

    private async Task<bool> AskAsync(string text)
    {
        var answer = new TaskCompletionSource<bool>();
        var no = new RelayCommand(() => answer.TrySetResult(false));
        Question = new GitQuestion(text, "End it", null, new RelayCommand(() => answer.TrySetResult(true)), no, no);
        try
        {
            return await answer.Task;
        }
        finally
        {
            Question = null;
        }
    }

    private void Tell(string? text, bool isBad)
    {
        StatusIsBad = isBad;
        StatusText = text;
    }

    private void Report(Exception ex) => Tell(ex.Message, isBad: true);
}
