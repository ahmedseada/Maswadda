using System.Windows.Input;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>One model that can be downloaded, and its download while it runs. Every open list shows the same one.</summary>
public sealed class ChatModelDownload : ObservableObject
{
    private readonly ChatModelDownloads _owner;
    private CancellationTokenSource? _running;
    private string? _status;
    private double? _percent;

    internal ChatModelDownload(ChatModelDownloads owner, string key, string title, string note, string? trialName, bool isListed)
    {
        (_owner, Key, Title, Note, TrialName, IsListed) = (owner, key, title, note, trialName, isListed);
        ActionCommand = new RelayCommand(() =>
        {
            if (IsRunning)
            {
                Cancel();
            }
            else
            {
                _ = _owner.StartAsync(this);
            }
        });
    }

    /// <summary>A key of the port's list, or the name on Hugging Face of a model that is not in it.</summary>
    internal string Key { get; }

    internal bool IsListed { get; }

    /// <summary>The name with the download's size.</summary>
    public string Title { get; }

    /// <summary>What it is good at, and its licence.</summary>
    public string Note { get; }

    /// <summary>What it is called once it is installed.</summary>
    internal string? TrialName { get; }

    /// <summary>Starts the download, or cancels it.</summary>
    public ICommand ActionCommand { get; }

    public string ActionLabel => IsRunning ? "Cancel" : "Download";

    public bool IsRunning => _running is not null;

    /// <summary>It is here; the row says so until the list is opened again.</summary>
    public bool IsDone { get; private set; }

    /// <summary>How far it is, or how it ended; null when it never ran.</summary>
    public string? Status
    {
        get => _status;
        internal set => SetProperty(ref _status, value);
    }

    /// <summary>0 to 100; null while the size is not known.</summary>
    public double? Percent
    {
        get => _percent;
        private set
        {
            if (SetProperty(ref _percent, value))
            {
                OnPropertyChanged(nameof(IsWaiting));
            }
        }
    }

    public bool IsWaiting => IsRunning && Percent is null;

    internal void Cancel() => _running?.Cancel();

    internal CancellationToken Begin()
    {
        _running = new CancellationTokenSource();
        IsDone = false;
        Percent = null;
        Status = "Starting…";
        RunningChanged();
        return _running.Token;
    }

    internal void Report(ModelDownloadProgress progress)
    {
        if (IsRunning)
        {
            Percent = progress.Percent;
            Status = progress.Total > 0
                ? $"{AiGuidance.FormatBytes(progress.Received)} of {AiGuidance.FormatBytes(progress.Total)} ({progress.Percent:0}%)"
                : AiGuidance.FormatBytes(progress.Received);
        }
    }

    internal void End(string? status, bool isDone = false)
    {
        IsDone = isDone;
        _running?.Dispose();
        _running = null;
        Percent = null;
        Status = status;
        RunningChanged();
    }

    private void RunningChanged()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsWaiting));
        OnPropertyChanged(nameof(ActionLabel));
    }
}

/// <summary>
/// The models that every choice of a chat model can get: what is offered, the downloads that run (Idrak's, through the ports),
/// and linking a folder. A download goes on when its list closes. Its state is for the UI thread.
/// </summary>
public sealed class ChatModelDownloads(
    IAiModelSetupPort setup, IIdrakModelCatalogPort fetcher, INotificationCenter? notifications = null, Func<string?>? pickFolder = null)
{
    private readonly Dictionary<string, ChatModelDownload> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The installed models changed through here.</summary>
    public event Action? InstalledChanged;

    public bool AnyRunning => _known.Values.Any(d => d.IsRunning);

    /// <summary>The models not here yet, smallest first, after the ones the user named; and a line about this computer.</summary>
    public async Task<(IReadOnlyList<ChatModelDownload> Models, string Computer)> ReadAsync()
    {
        (IReadOnlyList<RecommendedModelInfo> offered, string computer) = await Task.Run(() => (setup.GetMoreChatModels(), Describe(setup.GetMachineProfile())));
        List<ChatModelDownload> listed = [.. offered.Select(m => Known(m.Key, () => new ChatModelDownload(
            this, m.Key, $"{m.DisplayName} · {AiGuidance.FormatBytes(m.DownloadBytes)}", $"{m.Purpose} · {m.License}", m.InstalledName, isListed: true)))];
        foreach (ChatModelDownload removed in listed.Where(d => d is { IsDone: true, IsRunning: false }))
        {
            removed.End(null); // it was here once
        }

        return ([.. _known.Values.Where(d => d is { IsListed: false, IsDone: false }), .. listed], computer);
    }

    /// <summary>A model by its name on Hugging Face, as the user typed it.</summary>
    public ChatModelDownload Named(string name) =>
        Known(name.Trim(), () => new ChatModelDownload(this, name.Trim(), name.Trim(), "From Hugging Face", null, isListed: false));

    public async Task StartAsync(ChatModelDownload download)
    {
        ArgumentNullException.ThrowIfNull(download);
        if (download.IsRunning)
        {
            return;
        }

        CancellationToken ct = download.Begin();
        var progress = new Progress<ModelDownloadProgress>(download.Report);
        AiResult<string> result;
        try
        {
            result = await Task.Run(() => download.IsListed ? setup.DownloadAsync(download.Key, progress, ct) : fetcher.FetchModelAsync(download.Key, ct, progress), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = AiResult<string>.Fail(ex.Message);
        }

        // One the user named may be of a kind that cannot chat: it is then not among the models above.
        download.End(ct.IsCancellationRequested && !result.IsSuccess ? "Cancelled"
            : !result.IsSuccess ? result.Message ?? "The download failed."
            : download.IsListed ? "Downloaded" : "Downloaded. If it is not in the list above, it is not a chat model Idrak can run.", result.IsSuccess);
        if (result.IsSuccess)
        {
            Tell(result);
            InstalledChanged?.Invoke();
        }
    }

    /// <summary>Asks for a folder and links it; the files stay where they are.</summary>
    public async Task LinkFolderAsync()
    {
        if ((pickFolder ?? (() => PickFolder("Choose a model folder (it holds config.json and .safetensors, or .gguf files)")))() is { } folder)
        {
            Tell(await Task.Run(() => setup.LinkFolderAsync(folder)));
            InstalledChanged?.Invoke();
        }
    }

    internal static string? PickFolder(string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private static string Describe(MachineProfileInfo machine)
    {
        string[] cards = [.. (machine.Devices ?? []).Where(d => d is { IsAvailable: true, MemoryBytes: > 0 } && d.Id.Contains(':', StringComparison.Ordinal))
            .DistinctBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => $"{d.Name} with {AiGuidance.FormatBytes(d.MemoryBytes!.Value)}")];
        return $"This computer: {string.Join(", ", cards.Append($"{AiGuidance.FormatBytes(machine.TotalRamBytes)} RAM"))}. Idrak can say how a model fits once it is downloaded.";
    }

    private void Tell(AiResult<string> result) =>
        notifications?.Publish("AI models", result.Message ?? string.Empty, result.IsSuccess ? ToastSeverity.Success : ToastSeverity.Warning, NotificationCategory.Update);

    private ChatModelDownload Known(string key, Func<ChatModelDownload> create)
    {
        if (!_known.TryGetValue(key, out ChatModelDownload? known))
        {
            _known[key] = known = create();
        }

        return known;
    }
}
