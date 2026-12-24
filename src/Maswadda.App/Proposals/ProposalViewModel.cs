using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.Proposals;

/// <summary>
/// The one window for "the model proposes a list, the user ticks and edits it". It changes nothing itself: only
/// <see cref="AcceptCommand"/> hands the ticked items to the feature.
/// </summary>
public sealed class ProposalViewModel : ObservableObject
{
    private readonly ProposalRequest _request;
    private CancellationTokenSource? _asking;
    private string? _busyText;
    private string? _problemText;
    private bool _isAccepting;

    public ProposalViewModel(ProposalRequest request)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        AcceptCommand = new AsyncRelayCommand(AcceptAsync, () => !IsBusy && !_isAccepting && Ticked().Count > 0, ex => ProblemText = ex.Message);
        AgainCommand = new AsyncRelayCommand(AskAsync, () => !IsBusy && !_isAccepting, ex => ProblemText = ex.Message, allowReentrancy: true);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        TickAllCommand = new RelayCommand(() =>
        {
            bool tick = Items.Any(i => !i.IsTicked);
            foreach (ProposalItem item in Items)
            {
                item.IsTicked = tick;
            }
        });
    }

    public event EventHandler? CloseRequested;

    public string Title => _request.Title;
    public string About => _request.About;
    public string Hint => _request.Hint;
    public string AcceptLabel => _request.AcceptLabel;
    public IReadOnlyList<ProposalOption> Options => _request.Options;

    public ObservableCollection<ProposalItem> Items { get; } = [];

    public AsyncRelayCommand AcceptCommand { get; }
    public AsyncRelayCommand AgainCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand TickAllCommand { get; }

    /// <summary>What the model is doing now, or null.</summary>
    public string? BusyText
    {
        get => _busyText;
        private set
        {
            if (SetProperty(ref _busyText, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                NotifyCommands();
            }
        }
    }

    public bool IsBusy => _busyText is not null;

    public bool HasItems => Items.Count > 0;

    /// <summary>Why there is no list, or why the ticked items could not be made.</summary>
    public string? ProblemText
    {
        get => _problemText;
        private set => SetProperty(ref _problemText, value);
    }

    /// <summary>Asks the model for the list (again).</summary>
    public async Task AskAsync()
    {
        Stop();
        var asking = new CancellationTokenSource();
        _asking = asking;
        Clear();
        ProblemText = null;
        BusyText = "Idrak is reading…";
        var progress = new Progress<string>(text =>
        {
            if (_asking == asking && IsBusy)
            {
                BusyText = text;
            }
        });
        try
        {
            AiResult<IReadOnlyList<ProposalItem>> result = await _request.ProposeAsync(progress, asking.Token);
            if (_asking != asking)
            {
                return; // closed, or asked again
            }

            if (result.IsSuccess)
            {
                foreach (ProposalItem item in result.Value!)
                {
                    item.PropertyChanged += OnItemChanged;
                    Items.Add(item);
                }

                OnPropertyChanged(nameof(HasItems));
            }
            else
            {
                ProblemText = result.Message;
            }
        }
        finally
        {
            if (_asking == asking)
            {
                _asking = null;
                BusyText = null;
            }

            asking.Dispose();
        }
    }

    /// <summary>Stops the model; its answer is thrown away.</summary>
    public void Stop()
    {
        CancellationTokenSource? asking = _asking;
        _asking = null;
        asking?.Cancel();
    }

    private async Task AcceptAsync()
    {
        if (Ticked().FirstOrDefault(i => i.Date is { IsTimeReadable: false }) is { } unread)
        {
            ProblemText = $"\"{unread.Date!.TimeText}\" is not a time. Use HH:mm, for example 14:30.";
            return;
        }

        _isAccepting = true;
        NotifyCommands();
        try
        {
            ProblemText = await _request.AcceptAsync(Ticked());
            if (ProblemText is null)
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _isAccepting = false;
            NotifyCommands();
        }
    }

    // A text the user emptied is not wanted.
    private List<ProposalItem> Ticked() => [.. Items.Where(i => i.IsTicked && i.Text.Length > 0)];

    private void Clear()
    {
        foreach (ProposalItem item in Items)
        {
            item.PropertyChanged -= OnItemChanged;
        }

        Items.Clear();
        OnPropertyChanged(nameof(HasItems));
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => NotifyCommands();

    private void NotifyCommands()
    {
        AcceptCommand.NotifyCanExecuteChanged();
        AgainCommand.NotifyCanExecuteChanged();
    }
}
