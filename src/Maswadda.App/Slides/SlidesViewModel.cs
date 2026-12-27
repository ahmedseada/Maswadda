using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Slides;

namespace Maswadda.App.Slides;

/// <summary>
/// The window of a slide show (W17): the slides come one after another while the model writes, then the user changes, moves,
/// adds and deletes them. The show is kept as a card of the pad when the model is done, before it is shown and when the window closes.
/// </summary>
public sealed class SlidesViewModel : ObservableObject
{
    private const int NamedCards = 4;

    private readonly ISlidesPort _port;
    private readonly IUiDeliveryBus _bus;
    private readonly SlidesPad _pad;
    private readonly Func<SlideShow, string, Task> _keep;
    private readonly IReadOnlyList<Guid>? _keptFrom;
    private CancellationTokenSource? _writing;
    private SlideViewModel? _selected;
    private string? _problemText;
    private string? _noticeText;
    private string? _busyText;
    private string _kept;
    private SlideShow? _before;

    /// <param name="kept">The show of a slides card that is opened again, or null for a new one.</param>
    /// <param name="keptFrom">The cards a kept show was made from; null for the whole pad.</param>
    /// <param name="keep">Stores the show, and what it was made from (<see cref="SlideShowText.Mark"/>), as the pad's card.</param>
    public SlidesViewModel(ISlidesPort port, IUiDeliveryBus bus, SlidesPad pad, SlideShow? kept, IReadOnlyList<Guid>? keptFrom, Func<SlideShow, string, Task> keep)
    {
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _pad = pad ?? throw new ArgumentNullException(nameof(pad));
        _keep = keep ?? throw new ArgumentNullException(nameof(keep));
        _keptFrom = keptFrom?.Where(id => pad.Find(id) is not null).ToList() is { Count: > 0 } there ? there : null;
        SlideSource[] some = [.. pad.Sources.Where(s => kept is null ? s.IsSelected : _keptFrom?.Contains(s.Card.Id) == true)];
        CardChoices =
        [
            .. some.Length > 0 ? (ChoiceOption[])[new(some, kept is null ? $"Selected cards ({some.Length:N0})" : $"The same cards ({some.Length:N0})")] : [],
            new(pad.Sources, $"The whole pad ({pad.Sources.Count:N0})")
        ];
        SelectedCards = CardChoices[0];
        SelectedLanguage = Languages[0];

        WriteCommand = new AsyncRelayCommand(WriteAsync, () => !IsBusy, Report, allowReentrancy: true); // a stopped model may still be ending
        StopCommand = new RelayCommand(Stop);
        AddCommand = new RelayCommand(Add, () => CanEdit && HasSlides);
        DeleteCommand = new RelayCommand(Delete, () => CanEdit && Selected is { IsTitle: false });
        UpCommand = new RelayCommand(() => Move(-1), () => CanMove(-1));
        DownCommand = new RelayCommand(() => Move(1), () => CanMove(1));
        ShowCommand = new AsyncRelayCommand(ShowAsync, () => CanEdit && HasSlides, Report);
        OpenCardCommand = new RelayCommand<SlideCardLink>(card =>
        {
            if (card is not null)
            {
                CardLinks.Open?.Invoke(_pad.BoardId, card.Id);
            }
        });
        if (kept is not null)
        {
            Fill(kept);
        }

        _kept = Text(ToShow()); // cards that are gone are not a change of the user's
    }

    /// <summary>Show the slides full screen, from this one on.</summary>
    public event EventHandler<int>? ShowRequested;

    public static IReadOnlyList<ChoiceOption> Languages { get; } =
    [
        new(SlideLanguage.OfTheCards, "Language of the cards"),
        new(SlideLanguage.English, "English"),
        new(SlideLanguage.Arabic, "العربية")
    ];

    public string PadTitle => _pad.Title;

    public IReadOnlyList<ChoiceOption> CardChoices { get; }

    public ChoiceOption SelectedCards { get; set => SetProperty(ref field, value ?? field); }

    public ChoiceOption SelectedLanguage { get; set => SetProperty(ref field, value ?? field); }

    /// <summary>"3 private cards are left out", or null.</summary>
    public string? PrivateText => _pad.PrivateCards switch
    {
        0 => null,
        1 => "1 private card is never used.",
        var n => $"{n:N0} private cards are never used."
    };

    /// <summary>The title slide, then the others.</summary>
    public ObservableCollection<SlideViewModel> Slides { get; } = [];

    public SlideViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                NotifyCommands();
            }
        }
    }

    public AsyncRelayCommand WriteCommand { get; }
    public ICommand StopCommand { get; }
    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand UpCommand { get; }
    public RelayCommand DownCommand { get; }
    public AsyncRelayCommand ShowCommand { get; }
    public ICommand OpenCardCommand { get; }

    public bool HasSlides => Slides.Count > 0;

    public bool IsBusy => _writing is not null;

    /// <summary>The model does not write now.</summary>
    public bool CanEdit => !IsBusy;

    /// <summary>Neither slides nor work: the hint shows.</summary>
    public bool IsEmpty => !HasSlides && !IsBusy;

    public string WriteLabel => HasSlides ? "Write again" : "Write slides";

    public string? BusyText
    {
        get => _busyText;
        private set => SetProperty(ref _busyText, value);
    }

    public string? ProblemText
    {
        get => _problemText;
        private set => SetProperty(ref _problemText, value);
    }

    public string? NoticeText
    {
        get => _noticeText;
        private set => SetProperty(ref _noticeText, value);
    }

    public async Task WriteAsync()
    {
        await KeepAsync(); // "Write again" replaces the slides; undo on the pad brings these back
        _before = ToShow();
        var writing = new CancellationTokenSource();
        _writing = writing;
        ProblemText = NoticeText = null;
        BusyText = "Starting…";
        Fill(null);
        NotifyState();
        try
        {
            SlideCard[] cards = [.. ((IReadOnlyList<SlideSource>)SelectedCards.Value).Select(s => s.Card)];
            var request = new SlidesRequest(_pad.Title, cards, (SlideLanguage)SelectedLanguage.Value);
            AiResult<WrittenSlides> result = await Task.Run(() => _port.WriteAsync(request, new OnUi<SlideShow>(this, writing, ShowSoFar), new OnUi<string>(this, writing, step => BusyText = step), writing.Token));
            if (_writing != writing)
            {
                return; // stopped: what is there stays
            }

            _writing = null;
            if (result.Value is { } written)
            {
                ShowSoFar(written.Show);
                NoticeText = NoticeOf(written);
            }
            else
            {
                ProblemText = result.Message;
                BringBack();
            }

            NotifyState();
            await KeepAsync();
        }
        finally
        {
            if (_writing == writing)
            {
                _writing = null;
                NotifyState();
            }

            writing.Dispose();
        }
    }

    /// <summary>The window closes: stops the model and keeps what is there.</summary>
    public Task CloseAsync()
    {
        EndWriting();
        return KeepAsync();
    }

    /// <summary>The slides as they are now, or null without any.</summary>
    public SlideShow? ToShow() => HasSlides ? new SlideShow(Slides[0].Title.Trim(), [.. Slides.Skip(1).Select(s => s.ToSlide())]) : null;

    private void Stop()
    {
        if (!IsBusy)
        {
            return;
        }

        EndWriting();
        ProblemText = Slides.Count > 1 ? $"Stopped. The slides that were done are here ({Slides.Count - 1:N0})." : "Stopped. No slide was done.";
        BringBack();
        _ = KeepSafelyAsync();
    }

    /// <summary>A run without a single slide leaves the slides of before.</summary>
    private void BringBack()
    {
        if (Slides.Count <= 1)
        {
            Fill(_before);
            NotifyState();
        }
    }

    private void EndWriting()
    {
        CancellationTokenSource? writing = _writing;
        _writing = null;
        writing?.Cancel();
        NotifyState();
    }

    private async Task KeepSafelyAsync()
    {
        try
        {
            await KeepAsync();
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    private async Task KeepAsync()
    {
        SlideShow? show = ToShow();
        string text = Text(show);
        if (show is null || show.Slides.Count == 0 || text == _kept)
        {
            return;
        }

        string before = _kept;
        _kept = text;
        var cards = (IReadOnlyList<SlideSource>)SelectedCards.Value;
        try
        {
            await _keep(show, cards.Count == _pad.Sources.Count ? SlideShowText.WholePad : string.Join(',', cards.Select(c => c.Card.Id)));
        }
        catch
        {
            _kept = before; // the next time it is tried again
            throw;
        }
    }

    private async Task ShowAsync()
    {
        await KeepAsync();
        ShowRequested?.Invoke(this, Math.Max(0, Selected is { } slide ? Slides.IndexOf(slide) : 0));
    }

    private void Add()
    {
        int at = Selected is { } slide ? Slides.IndexOf(slide) + 1 : Slides.Count;
        var added = new SlideViewModel(_pad, new Slide(string.Empty, [], []));
        Slides.Insert(at, added);
        Selected = added;
        NotifyState();
    }

    private void Delete()
    {
        if (Selected is not { IsTitle: false } slide)
        {
            return;
        }

        int at = Slides.IndexOf(slide);
        Slides.RemoveAt(at);
        Selected = Slides[Math.Min(at, Slides.Count - 1)];
        NotifyState();
    }

    private bool CanMove(int by) =>
        CanEdit && Selected is { IsTitle: false } slide && Slides.IndexOf(slide) + by is var to && to >= 1 && to < Slides.Count;

    private void Move(int by)
    {
        if (CanMove(by))
        {
            int at = Slides.IndexOf(Selected!);
            Slides.Move(at, at + by);
            NotifyState();
        }
    }

    // The slides so far: those that are here already stay as they are, so the one the user looks at does not flicker.
    private void ShowSoFar(SlideShow show)
    {
        if (!HasSlides)
        {
            Slides.Add(new SlideViewModel(_pad, new Slide(show.Title, [], []), isTitle: true));
            Selected = Slides[0];
        }

        Slides[0].Title = show.Title;
        bool followsLast = Selected == Slides[^1];
        for (int i = 0; i < show.Slides.Count; i++)
        {
            if (i + 1 < Slides.Count && Text(Slides[i + 1].ToSlide()) == Text(show.Slides[i]))
            {
                continue;
            }

            while (Slides.Count > i + 1)
            {
                Slides.RemoveAt(Slides.Count - 1);
            }

            Slides.Add(new SlideViewModel(_pad, show.Slides[i]));
        }

        while (Slides.Count > show.Slides.Count + 1)
        {
            Slides.RemoveAt(Slides.Count - 1);
        }

        if (followsLast || Selected is null || !Slides.Contains(Selected))
        {
            Selected = Slides[^1];
        }

        NotifyState();
    }

    private void Fill(SlideShow? show)
    {
        Slides.Clear();
        Selected = null;
        if (show is not null)
        {
            ShowSoFar(show);
            Selected = Slides[0];
        }
    }

    private static string? NoticeOf(WrittenSlides written)
    {
        var lines = new List<string>();
        if (written.NotShown.Count > 0)
        {
            string more = written.NotShown.Count > NamedCards ? $" and {written.NotShown.Count - NamedCards:N0} more" : string.Empty;
            lines.Add($"Not on a slide: {string.Join(", ", written.NotShown.Take(NamedCards).Select(t => $"“{t}”"))}{more}.");
        }

        if (written.DroppedPoints > 0)
        {
            lines.Add($"Left out, because the words or numbers are not on the cards: {written.DroppedPoints:N0} {(written.DroppedPoints == 1 ? "point" : "points")}.");
        }

        if (written.Notice is { } notice)
        {
            lines.Add(notice);
        }

        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    private static string Text(Slide slide) => $"{slide.Title}\n{string.Join('\n', slide.Points)}\n{string.Join(',', slide.Cards)}";

    private static string Text(SlideShow? show) => show is null ? string.Empty : $"{show.Title}\n\n{string.Join("\n\n", show.Slides.Select(Text))}";

    private void Report(Exception ex) => ProblemText = ex.Message;

    private void NotifyState()
    {
        for (int i = 0; i < Slides.Count; i++)
        {
            Slides[i].Number = i + 1;
        }

        OnPropertyChanged(nameof(HasSlides));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(WriteLabel));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        WriteCommand.NotifyCanExecuteChanged();
        ShowCommand.NotifyCanExecuteChanged();
        AddCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        UpCommand.NotifyCanExecuteChanged();
        DownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Reports of one run, on the window's thread; those that come after its end are dropped.</summary>
    private sealed class OnUi<T>(SlidesViewModel owner, CancellationTokenSource run, Action<T> show) : IProgress<T>
    {
        public void Report(T value) => _ = owner._bus.RunOnUiAsync(() =>
        {
            if (owner._writing == run)
            {
                show(value);
            }
        });
    }
}
