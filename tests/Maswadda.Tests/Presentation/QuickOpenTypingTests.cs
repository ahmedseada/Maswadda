using System.Collections.Specialized;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>Quick Open while the user types: when it searches, and that nothing acts on the results of an older text.</summary>
[Trait("Category", "Presentation")]
public sealed class QuickOpenTypingTests
{
    private readonly StoppedClock _clock = new();
    private readonly HeldCardSearch _cards = new();
    private readonly List<string> _ran = [];
    private readonly QuickOpenViewModel _quickOpen;

    public QuickOpenTypingTests()
    {
        _quickOpen = new QuickOpenViewModel(new NoNotifications(), cardSearch: _cards, clock: _clock);
        _quickOpen.Open(Catalog());
    }

    [Fact]
    public async Task TheFirstLetterAndClearing_AreAnsweredAtOnce_TheRestAfterThePause()
    {
        await TypeAsync("m", passTime: false);
        Assert.Equal(["Meeting pad", "Monday pad"], Titles());

        _quickOpen.Query = "me";
        _quickOpen.Query = "mee";
        Assert.Equal(["Meeting pad", "Monday pad"], Titles()); // the old rows stay
        _clock.Pass(QuickOpenViewModel.TypingPause - TimeSpan.FromMilliseconds(1));
        Assert.Equal(["m"], _cards.Asked);
        _clock.Pass(TimeSpan.FromMilliseconds(1));
        await _quickOpen.PendingSearch;
        Assert.Equal(["Meeting pad"], Titles());
        Assert.Equal(["m", "mee"], _cards.Asked);

        _quickOpen.Query = "";
        Assert.Equal(["Meeting pad", "Monday pad", "Notes"], Titles().Order());
        await TypeAsync("mo", passTime: false);
        Assert.Equal(["Monday pad"], Titles());
    }

    [Fact]
    public async Task EachKeyStartsThePauseAgain()
    {
        await TypeAsync("m", passTime: false);
        foreach (string text in new[] { "me", "mee", "meet" })
        {
            _quickOpen.Query = text;
            _clock.Pass(QuickOpenViewModel.TypingPause / 2);
        }

        Assert.Equal(["m"], _cards.Asked);
        _clock.Pass(QuickOpenViewModel.TypingPause / 2);
        await _quickOpen.PendingSearch;
        Assert.Equal(["m", "meet"], _cards.Asked);
    }

    [Fact]
    public async Task EnterDuringThePause_SearchesAtOnce_AndOpensTheFirstResultOfTheNewText()
    {
        await TypeAsync("m", passTime: false);
        Assert.Equal("Meeting pad", _quickOpen.SelectedEntry!.Title);

        _quickOpen.Query = "mo";
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        Assert.Empty(_ran);
        await _quickOpen.PendingSearch;

        Assert.Equal(["Monday pad"], _ran);
        Assert.False(_quickOpen.IsOpen);
        Assert.Empty(_quickOpen.FilteredEntries);
    }

    [Fact]
    public async Task EnterWhileTheCardsAreSearched_WaitsForThem_SoACardAboveTheCommandsIsOpened()
    {
        await TypeAsync("m", passTime: false);
        _cards.Hold();
        _quickOpen.Query = "note"; // the card "Notes" is listed above the command "Note settings"
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        _quickOpen.ExecuteSelectedCommand.Execute(null); // a held key
        await _cards.Reached;
        Assert.Empty(_ran);
        Assert.True(_quickOpen.IsOpen);

        _cards.Release();
        await _quickOpen.PendingSearch;
        Assert.Equal(["Notes"], _ran);
    }

    [Fact]
    public async Task EnterAfterAnEmptyResult_AndOnATextWithoutResults()
    {
        await TypeAsync("zz", passTime: false);
        Assert.True(_quickOpen.IsEmptyResult);
        _quickOpen.Query = "zzz";
        Assert.True(_quickOpen.IsEmptyResult); // no flash of an empty list
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        await _quickOpen.PendingSearch;
        Assert.Empty(_ran);
        Assert.True(_quickOpen.IsOpen);
        Assert.Contains("zzz", _quickOpen.EmptyStateText, StringComparison.Ordinal);

        _quickOpen.Query = "mo";
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        await _quickOpen.PendingSearch;
        Assert.Equal(["Monday pad"], _ran);
    }

    [Fact]
    public async Task ArrowsDuringThePause_MoveInTheNewResults_AndEnterTakesThatRow()
    {
        await TypeAsync("mee", passTime: false);
        _quickOpen.Query = "m";
        _quickOpen.MoveSelection(1);
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        await _quickOpen.PendingSearch;
        Assert.Equal(["Monday pad"], _ran);
    }

    [Fact]
    public async Task TypingOnAfterEnter_TakesTheEnterBack()
    {
        await TypeAsync("m", passTime: false);
        _cards.Hold();
        _quickOpen.Query = "me";
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        await _cards.Reached;
        _quickOpen.Query = "mee";
        _cards.Release();
        _clock.Pass(QuickOpenViewModel.TypingPause);
        await _quickOpen.PendingSearch;
        Assert.Empty(_ran);
        Assert.True(_quickOpen.IsOpen);
        Assert.Equal(["Meeting pad"], Titles());
    }

    [Theory]
    [InlineData("mo", "Monday pad")]
    [InlineData("mee", null)] // the clicked pad is not in the new results
    public async Task ClickingARowOfAnOlderText_OpensItOnlyIfTheNewTextFindsItToo(string text, string? opened)
    {
        await TypeAsync("m", passTime: false);
        QuickOpenEntry monday = _quickOpen.FilteredEntries.Single(e => e.Title == "Monday pad");
        _quickOpen.Query = text;
        _quickOpen.ExecuteEntry(monday);
        Assert.Empty(_ran);
        await _quickOpen.PendingSearch;
        Assert.Equal(opened is null ? [] : [opened], _ran);
        Assert.Equal(opened is null, _quickOpen.IsOpen);
    }

    [Fact]
    public async Task ClosingAndOpeningAgainDuringASearch_ShowsNothingOfIt()
    {
        await TypeAsync("m", passTime: false);
        _cards.Hold();
        _quickOpen.Query = "mee";
        _clock.Pass(QuickOpenViewModel.TypingPause);
        await _cards.Reached;
        Task late = _quickOpen.PendingSearch;

        _quickOpen.Close();
        Assert.Empty(_quickOpen.FilteredEntries);
        _quickOpen.Open(Catalog());
        List<QuickOpenEntry> shown = [.. _quickOpen.FilteredEntries];
        _cards.Release();
        await late;
        Assert.Equal(shown, _quickOpen.FilteredEntries);
        Assert.False(_quickOpen.IsSearching);

        // Closing during the pause: the search never starts.
        await TypeAsync("m", passTime: false);
        _quickOpen.Query = "mee";
        int asked = _cards.Asked.Count;
        _quickOpen.Close();
        _clock.Pass(QuickOpenViewModel.TypingPause);
        await _quickOpen.PendingSearch;
        Assert.Equal(asked, _cards.Asked.Count);
        Assert.Empty(_quickOpen.FilteredEntries);
    }

    [Fact]
    public async Task NewResults_ChangeOnlyTheRowsThatDiffer_AndTheFirstOfEachGroupHasItsName()
    {
        await TypeAsync("mo", passTime: false);
        var changes = new List<NotifyCollectionChangedAction>();
        _quickOpen.FilteredEntries.CollectionChanged += (_, e) => changes.Add(e.Action);
        await TypeAsync("mo ");
        Assert.Empty(changes);

        _quickOpen.Query = "";
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);
        Assert.Equal([QuickOpenViewModel.RecentPadsGroup, null, QuickOpenViewModel.RecentCardsGroup], _quickOpen.FilteredEntries.Select(e => e.Heading));
    }

    [Fact]
    public void CardsOfTheOtherPads_AreAdded_WithoutMovingTheSelection_AndKeepAPendingEnter() => ElementScreen.OnUi(async () =>
    {
        var others = new TaskCompletionSource<IReadOnlyList<SearchableCard>>();
        _quickOpen.Close();
        _quickOpen.Open(Catalog(others.Task));
        await TypeAsync("m", passTime: false);
        _quickOpen.MoveSelection(1);
        Assert.Equal("Monday pad", _quickOpen.SelectedEntry!.Title);

        others.SetResult([Card("Milk")]);
        await UntilAsync(() => Titles().Contains("Milk"));
        Assert.Equal("Monday pad", _quickOpen.SelectedEntry!.Title);

        others = new();
        _quickOpen.Open(Catalog(others.Task), initialQuery: "m");
        await _quickOpen.PendingSearch;
        _cards.Hold();
        _quickOpen.Query = "mil";
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        await _cards.Reached;
        others.SetResult([Card("Milk")]);
        await UntilAsync(() => !_quickOpen.IsLoadingCards);
        _cards.Release();
        await _quickOpen.PendingSearch;
        Assert.Equal(["Milk"], _ran);
    });

    [Fact]
    public void AllRowsAreThereAtOnce_AndANewTextTakesOver() => ElementScreen.OnUi(async () =>
    {
        await TypeAsync("mo", passTime: false);
        _quickOpen.Query = "";
        Assert.Equal(["Meeting pad", "Monday pad", "Notes"], Titles()); // no frame can show only some of them
        _quickOpen.Query = "mo";
        _quickOpen.ExecuteEntry(_quickOpen.FilteredEntries[0]); // "Meeting pad", which "mo" does not find
        await _quickOpen.PendingSearch;
        Assert.Empty(_ran);
        Assert.Equal(["Monday pad"], Titles());

        _quickOpen.Query = "";
        _quickOpen.MoveSelection(1);
        _quickOpen.ExecuteSelectedCommand.Execute(null);
        Assert.Equal(["Monday pad"], _ran);
    });

    [Fact]
    public async Task OnlyASlowSearchSaysSo()
    {
        await TypeAsync("m", passTime: false);
        Assert.Equal(string.Empty, _quickOpen.StatusText);
        _cards.Hold();
        _quickOpen.Query = "me";
        _clock.Pass(QuickOpenViewModel.TypingPause);
        await _cards.Reached;
        Assert.Equal(string.Empty, _quickOpen.StatusText);
        _clock.Pass(QuickOpenViewModel.SlowAfter);
        Assert.Equal("Searching…", _quickOpen.StatusText);
        _cards.Release();
        await _quickOpen.PendingSearch;
        Assert.Equal(string.Empty, _quickOpen.StatusText);
    }

    [Fact]
    public async Task WhileOnlyMoreCardsCanBeFound_TheOldRowsStay_ButNotForLong()
    {
        await TypeAsync("m", passTime: false);
        _cards.ReportsEarly = true;
        _cards.Hold();
        _quickOpen.Query = "zz";
        _clock.Pass(QuickOpenViewModel.TypingPause);
        await _cards.Reached;
        await Task.Delay(50);
        Assert.Equal(["Meeting pad", "Monday pad"], Titles());
        _cards.Release();
        await _quickOpen.PendingSearch;
        Assert.Empty(Titles());
        Assert.True(_quickOpen.IsEmptyResult);
    }

    [Fact]
    public void ALateCardAboveTheSelectedFirstRow_LeavesItSelected() => ElementScreen.OnUi(async () =>
    {
        var others = new TaskCompletionSource<IReadOnlyList<SearchableCard>>();
        _quickOpen.Close();
        _quickOpen.Open(Catalog(others.Task));
        await TypeAsync("no", passTime: false);
        Assert.Equal("Notes", _quickOpen.SelectedEntry!.Title);
        _cards.NewestFirst = true;
        others.SetResult([Card("Nougat")]);
        await UntilAsync(() => Titles().Contains("Nougat"));
        Assert.Equal(["Nougat", "Notes"], Titles().Take(2));
        Assert.Equal("Notes", _quickOpen.SelectedEntry!.Title);
    });

    [Fact]
    public async Task CommandsAndElements_WaitToo_AndTheirWholeListsDoNot()
    {
        _quickOpen.Query = ">";
        Assert.Equal(["Note settings"], Titles());
        await TypeAsync(">n", passTime: false);
        _quickOpen.Query = ">nx";
        Assert.Equal(["Note settings"], Titles());
        _clock.Pass(QuickOpenViewModel.TypingPause);
        await _quickOpen.PendingSearch;
        Assert.True(_quickOpen.IsEmptyResult);
        Assert.Empty(_cards.Asked);

        _quickOpen.Query = "+";
        Assert.True(_quickOpen.IsAddMode);
        Assert.False(_quickOpen.IsEmptyResult);
    }

    [Fact]
    public async Task AFailedCardSearch_StillShowsTheRest()
    {
        await TypeAsync("m", passTime: false);
        _cards.Fails = true;
        await TypeAsync("mo");
        Assert.Equal(["Monday pad"], Titles());
        Assert.False(_quickOpen.IsSearching);
    }

    private async Task TypeAsync(string text, bool passTime = true)
    {
        _quickOpen.Query = text;
        if (passTime)
        {
            _clock.Pass(QuickOpenViewModel.TypingPause);
        }

        await _quickOpen.PendingSearch.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private List<string> Titles() => _quickOpen.FilteredEntries.Select(e => e.Title).ToList();

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private static SearchableCard Card(string title) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Pad", title, string.Empty, "NOTE", CanvasItemType.Text, DateTimeOffset.UnixEpoch, IsOnOpenPad: true);

    private QuickOpenCatalog Catalog(Task<IReadOnlyList<SearchableCard>>? others = null) => new()
    {
        Pads =
        [
            new QuickOpenPad(Guid.NewGuid(), "Meeting pad", false, null, DateTimeOffset.UnixEpoch.AddDays(1), false),
            new QuickOpenPad(Guid.NewGuid(), "Monday pad", false, null, DateTimeOffset.UnixEpoch, false)
        ],
        OpenPadCards = [Card("Notes")],
        LoadOtherCards = others is null ? null : _ => others,
        Commands = [new ActionDescriptor("note.settings", "Note settings", new RelayCommand(() => _ran.Add("Note settings")))],
        OpenPad = pad => _ran.Add(pad.Title),
        OpenCard = card => _ran.Add(card.Title)
    };

    /// <summary>Finds cards by the start of their title; it can be held in the middle of a search.</summary>
    private sealed class HeldCardSearch : ICardSearchProvider
    {
        private TaskCompletionSource? _held;
        private TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Asked { get; } = [];

        public bool Fails { get; set; }

        /// <summary>Tells the first hits (none) before it waits, as the search by meaning does.</summary>
        public bool ReportsEarly { get; set; }

        public bool NewestFirst { get; set; }

        public Task Reached => _reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

        public void Hold()
        {
            _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Release()
        {
            _held!.SetResult();
            _held = null;
        }

        public async Task<IReadOnlyList<CardSearchHit>> SearchAsync(string query, IReadOnlyList<SearchableCard> cards, int limit, CancellationToken ct = default,
            IProgress<IReadOnlyList<CardSearchHit>>? early = null)
        {
            lock (Asked)
            {
                Asked.Add(query);
            }

            if (ReportsEarly)
            {
                early?.Report([]);
            }

            if (_held is { } held)
            {
                _reached.TrySetResult();
                await held.Task; // goes on when it is dropped, as a slow search does
            }

            return Fails
                ? throw new InvalidOperationException("broken")
                : (NewestFirst ? cards.Reverse() : cards).Where(c => c.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase)).Select(c => new CardSearchHit(c, 0, null, null)).ToList();
        }
    }

    /// <summary>Time passes only when a test says so.</summary>
    private sealed class StoppedClock : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private TimeSpan _now;

        public void Pass(TimeSpan time)
        {
            _now += time;
            foreach (Timer timer in _timers.Where(t => t.Due <= _now).ToList())
            {
                _timers.Remove(timer);
                timer.Ring();
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        private sealed class Timer(StoppedClock clock, TimerCallback callback, object? state) : ITimer
        {
            public TimeSpan Due { get; private set; }

            public void Ring() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                clock._timers.Remove(this);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    Due = clock._now + dueTime;
                    clock._timers.Add(this);
                }

                return true;
            }

            public void Dispose() => clock._timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class NoNotifications : INotificationCenter
    {
        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
        {
        }

        public void ReportCrash(string context, Exception exception) => throw exception;
    }
}
