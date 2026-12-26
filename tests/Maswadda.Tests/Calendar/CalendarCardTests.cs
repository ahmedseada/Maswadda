using System.Globalization;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Calendar;

/// <summary>Calendar and Agenda cards on a real board (SQLite in a temp folder), with a fake Outlook.</summary>
public sealed class CalendarCardTests : IAsyncLifetime
{
    private static readonly TimeZoneInfo Cet = ReminderElementCoreTests.Cet;
    private static readonly DateTime Today = new(2026, 12, 25);
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));
    private readonly InMemorySettingsService _settings = new();
    private readonly FakeOutlookPort _outlook = new();
    private readonly PickedFile _files = new();
    private ElementBoardHarness _harness = null!;
    private CalendarFeedService _feed = null!;

    public async Task InitializeAsync() =>
        _harness = await ElementBoardHarness.CreateAsync((_, provider) =>
        {
            _feed = new CalendarFeedService(provider.GetRequiredService<IScheduledElementQuery>(), provider.GetRequiredService<TaskDashboardService>(), _clock, _settings, _outlook);
            return new DictionaryServiceProvider().Add(_feed).Add<IDateTimeProvider>(_clock).Add<ISettingsService>(_settings).Add<IOutlookCalendarPort>(_outlook).Add<IElementFilePicker>(_files)
                .Add(provider.GetRequiredService<PadVariables>());
        });

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task Variables_ShowTheirValues_AndTheEventKeepsTheNames()
    {
        PadVariables variables = _harness.Provider.GetRequiredService<PadVariables>();
        PadVariable room = await variables.SaveAsync(new PadVariable { Name = "room" }, "Hall 2");
        await variables.SaveAsync(new PadVariable { Name = "pin", IsSecret = true }, "s3cret");
        (_, CalendarElementViewModel calendar) = await OpenAsync<CalendarElementViewModel>(CanvasItemType.Calendar);
        calendar.BeginNew(Today);
        (calendar.Form!.Title, calendar.Form.Place) = ("Review in {{room}}", "{{room}} {{pin}}");
        await Run(calendar.SaveEventCommand);

        CalendarEntryViewModel Line() => calendar.Days.SelectMany(d => d.Entries).Single();
        Assert.Equal(("Review in Hall 2", "Hall 2 {{pin}}"), (Line().Title, Line().Place));
        Assert.Contains("Review in Hall 2", Line().Details, StringComparison.Ordinal);
        room = await variables.SaveAsync(room, "Hall 3");
        for (int i = 0; i < 100 && Line().Title != "Review in Hall 3"; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("Review in Hall 3", Line().Title);
        calendar.OpenEntryCommand.Execute(Line());
        Assert.Equal("Review in {{room}}", calendar.Form!.Title);

        using var folder = new Validation.TempFolder("MswCalendar");
        _files.Path = Path.Combine(folder.Path, "own.ics");
        calendar.ExportCommand.Execute(null);
        await Eventually.WrittenAsync(_files.Path!);
        string file = await File.ReadAllTextAsync(_files.Path);
        Assert.Contains("Review in Hall 3", file, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", file, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OwnEvents_AreAddedEditedAndDeletedOnTheCard_AndSurviveAReload()
    {
        (_, CalendarElementViewModel calendar) = await OpenAsync<CalendarElementViewModel>(CanvasItemType.Calendar);
        Assert.Equal(42, calendar.Days.Count);
        Assert.Equal("December 2026", calendar.HeaderText);
        Assert.Equal(DayOfWeek.Sunday, calendar.Days[0].Date.DayOfWeek);
        Assert.Equal(Today, calendar.Days.Single(d => d.IsToday).Date);

        calendar.SelectDayCommand.Execute(calendar.Days.Single(d => d.Date == new DateTime(2026, 12, 30)));
        calendar.AddEventCommand.Execute(null);
        calendar.Form!.Title = "زيارة";
        calendar.Form.StartTime = "abc";
        await Run(calendar.SaveEventCommand);
        Assert.True(calendar.HasForm);
        Assert.Contains("start time", calendar.Form.Error, StringComparison.Ordinal);
        calendar.Form.StartTime = "2:30 pm";
        calendar.Form.EndTime = "13:00";
        await Run(calendar.SaveEventCommand);
        Assert.Contains("not after", calendar.Form.Error, StringComparison.Ordinal);
        calendar.Form.EndTime = "15:00";
        await Run(calendar.SaveEventCommand);
        Assert.False(calendar.HasForm);
        CalendarEntryViewModel shown = Assert.Single(calendar.SelectedEntries);
        Assert.Equal(("زيارة", new DateTime(2026, 12, 30, 14, 30, 0)), (shown.Title, shown.Entry.Start));

        CalendarElementCore stored = CalendarElementCore.Load((await _harness.Items.GetByIdAsync(calendar.Id))!.TextContent, Cet);
        Assert.Equal("زيارة", Assert.Single(stored.Events).Title);

        calendar.OpenEntryCommand.Execute(shown);
        Assert.False(calendar.Form!.IsNew);
        calendar.Form.IsAllDay = true;
        calendar.Form.EndTime = string.Empty;
        calendar.Form.EndDate = new DateTime(2026, 12, 31);
        await Run(calendar.SaveEventCommand);
        Assert.Equal([30, 31], calendar.Days.Where(d => d.Entries.Count > 0).Select(d => d.Date.Day));

        calendar.OpenEntryCommand.Execute(calendar.SelectedEntries[0]);
        await Run(calendar.DeleteEventCommand);
        Assert.DoesNotContain(calendar.Days, d => d.Entries.Count > 0);
    }

    [Fact]
    public async Task Calendar_MovesByMonthAndWeek()
    {
        (_, CalendarElementViewModel calendar) = await OpenAsync<CalendarElementViewModel>(CanvasItemType.Calendar);
        calendar.NextCommand.Execute(null);
        Assert.Equal("January 2027", calendar.HeaderText);
        calendar.TodayCommand.Execute(null);
        await Run(calendar.SetViewCommand, "Week");
        Assert.Equal((7, 1), (calendar.Days.Count, calendar.Rows));
        Assert.Equal("20 Dec – 26 Dec 2026", calendar.HeaderText);
        calendar.PreviousCommand.Execute(null);
        Assert.Equal(new DateTime(2026, 12, 13), calendar.Days[0].Date);
    }

    [Fact]
    public async Task ShowAlso_ReadsTheSourcesOfEveryPad_WithoutCopyingThem_AndAClickGoesThere()
    {
        Board other = await _harness.Workspace.CreateBoardAsync("Other");
        CanvasItem reminder = await SaveAsync(other.Id, CanvasItemType.Reminder, "R", Reminder("Pay", new DateTime(2026, 12, 20, 9, 0, 0), ReminderRepeat.None));
        await SaveAsync(other.Id, CanvasItemType.Reminder, "W", Reminder("Water", new DateTime(2026, 12, 26, 9, 0, 0), ReminderRepeat.Weekly));
        CanvasItem task = CanvasItem.Create(other.Id, CanvasItemType.Text, "Ship it", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, _clock.UtcNow, textContent: "x", isTask: true);
        task.SetMetadata(TaskDue.With(CardMetadata.Empty, new ReadDate(Today.AddDays(1), false)).ToJson(), _clock.UtcNow);
        await _harness.Items.SaveAsync(task);
        var events = new CalendarElementCore(null, Cet);
        events.Save(CalendarCoreTests.At("Dinner", Today.AddHours(19), Cet), _clock);
        await SaveAsync(other.Id, CanvasItemType.Calendar, "Family", events.Save());

        (Board pad, AgendaElementViewModel agenda) = await OpenAsync<AgendaElementViewModel>(CanvasItemType.Agenda);
        Assert.True(agenda.IsEmpty);
        await ShowAsync(agenda, new CalendarElementData { ShowRemindersAndTasks = true, ShowOtherCards = true });
        Assert.Equal(["Overdue: Pay", "Today: Dinner", "Tomorrow: Ship it, Water", "Later: Water"], Groups(agenda));

        Assert.Empty(CalendarElementCore.Load((await _harness.Items.GetByIdAsync(agenda.Id))!.TextContent).Events);
        Assert.Equal(string.Empty, agenda.ToPlainText());

        (Guid Board, Guid Card)? opened = null;
        Action<Guid, Guid>? before = CardLinks.Open;
        CardLinks.Open = (b, c) => opened = (b, c);
        try
        {
            agenda.OpenEntryCommand.Execute(agenda.Groups[0].Entries[0]);
        }
        finally
        {
            CardLinks.Open = before;
        }

        Assert.Equal((other.Id, reminder.Id), opened);
        Assert.False(agenda.HasForm);
        Assert.NotEqual(other.Id, pad.Id);

        await ShowAsync(agenda, new CalendarElementData());
        Assert.True(agenda.IsEmpty);
    }

    [Fact]
    public async Task Outlook_IsAskedOnlyWithTheSettingAndTheChoice_AndStartsOnlyOnAClick()
    {
        _outlook.Appointments = [new OutlookAppointment("Board meeting", Today.AddHours(12), Today.AddHours(13), false, "HQ", false)];
        (_, AgendaElementViewModel agenda) = await OpenAsync<AgendaElementViewModel>(CanvasItemType.Agenda);
        await ShowAsync(agenda, new CalendarElementData { ShowOutlook = true });
        Assert.False(agenda.IsOutlookOn);
        Assert.Empty(_outlook.Asked);

        _outlook.State = OutlookState.NotRunning;
        await _settings.SaveAsync(_settings.Current with { ShowOutlookCalendar = true });
        await agenda.LoadOutlookAsync(false);
        Assert.All(_outlook.Asked, mayStart => Assert.False(mayStart));
        Assert.True(agenda.CanOpenOutlook);
        Assert.Equal("Outlook is closed.", agenda.OutlookMessage);

        _outlook.State = OutlookState.Ok;
        await Run(agenda.OpenOutlookCommand);
        Assert.True(_outlook.Asked[^1]);
        Assert.Equal(["Today: Board meeting"], Groups(agenda));
        Assert.False(agenda.HasOutlookMessage);

        // It stays on screen: not in the text of the card, the stored card, or an exported file.
        Assert.DoesNotContain("Board meeting", agenda.ToPlainText() + agenda.SearchText + agenda.AiContextText + (await _harness.Items.GetByIdAsync(agenda.Id))!.TextContent, StringComparison.Ordinal);
        agenda.ExportShownCommand.Execute(null);
        Assert.Null(_files.Saved);

        await _settings.SaveAsync(_settings.Current with { ShowOutlookCalendar = false });
        await agenda.LoadOutlookAsync(false);
        Assert.True(agenda.IsEmpty);
    }

    [Fact]
    public async Task Import_ShowsTheEventsFirst_AndAddsOnlyTheChosen_AndExportWritesThem()
    {
        (_, CalendarElementViewModel calendar) = await OpenAsync<CalendarElementViewModel>(CanvasItemType.Calendar);
        string path = _files.Path = System.IO.Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, IcsCalendar.Write(
                [CalendarCoreTests.At("موعد", Today.AddHours(10), Cet, alert: 0), CalendarCoreTests.At("No", Today.AddHours(11), Cet)], _clock.UtcNow, Cet));
            await Run(calendar.ImportCommand);
            Assert.Equal(["موعد", "No"], calendar.ImportRows!.Select(r => r.Text));
            Assert.DoesNotContain(calendar.Days, d => d.Entries.Count > 0);
            calendar.ImportRows![1].IsSelected = false;
            await Run(calendar.AddImportedCommand);
            Assert.False(calendar.HasImport);
            Assert.Equal("موعد", Assert.Single(calendar.SelectedEntries).Title);

            File.Delete(path);
            calendar.ExportCommand.Execute(null);
            await Eventually.WrittenAsync(path);
            Assert.Equal("موعد", Assert.Single(IcsCalendar.Read(await File.ReadAllTextAsync(path), Cet).Events).Title);

            await Run(calendar.ImportCommand);
            calendar.CancelImportCommand.Execute(null);
            Assert.Single(calendar.SelectedEntries);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OtherCards_GetADueDateAndCalendarActions_OnlyWhereTheyBelong()
    {
        await _harness.OpenPadAsync(
            id => CanvasItem.Create(id, CanvasItemType.Text, "Task", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, _clock.UtcNow, textContent: "x", isTask: true),
            id => CanvasItem.Create(id, CanvasItemType.Text, "Note", CanvasRect.Create(0, 200, 200, 100), StorageMode.Inline, _clock.UtcNow, textContent: "x"),
            id => CanvasItem.Create(id, CanvasItemType.Reminder, "Rem", CanvasRect.Create(0, 400, 200, 100), StorageMode.Inline, _clock.UtcNow, textContent: Reminder("Call", Today.AddHours(15), ReminderRepeat.None)));
        CanvasItemViewModel Card(string title) => _harness.Board.Items.Single(i => i.Title == title);
        string[] Ids(string title) => [.. Card(title).GetActions(((IElementHost)_harness.Board).CreateActionContext()).Select(a => a.Id)];
        Assert.Contains("card.task.due", Ids("Task"));
        Assert.DoesNotContain("card.task.due", Ids("Note"));
        Assert.Contains("reminder.ics", Ids("Rem"));
        Assert.DoesNotContain("reminder.outlook", Ids("Rem"));
        await _settings.SaveAsync(_settings.Current with { ShowOutlookCalendar = true });
        Assert.Contains("reminder.outlook", Ids("Rem"));

        await Card("Task").SetTaskDueDateAsync(new ReadDate(Today, false));
        TaskEntry entry = Assert.Single((await _harness.Provider.GetRequiredService<TaskDashboardService>().LoadAsync()).Pads.Single().Tasks);
        Assert.Equal(Today, entry.Due!.Value.Value);
    }

    private static string[] Groups(AgendaElementViewModel agenda) => [.. agenda.Groups.Select(g => $"{g.Title}: {string.Join(", ", g.Entries.Select(e => e.Title))}")];

    private string Reminder(string text, DateTime local, ReminderRepeat repeat)
    {
        ReminderElementCore core = ReminderElementCore.CreateNew(text, _clock, Cet);
        core.RescheduleLocal(local);
        core.SetRepeat(repeat);
        return core.Save();
    }

    private async Task<CanvasItem> SaveAsync(Guid board, CanvasItemType type, string title, string text)
    {
        CanvasItem item = CanvasItem.Create(board, type, title, CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _clock.UtcNow, textContent: text);
        await _harness.Items.SaveAsync(item);
        return item;
    }

    private async Task<(Board Pad, T Card)> OpenAsync<T>(CanvasItemType type)
        where T : CalendarCardViewModel
    {
        Board pad = await _harness.OpenPadAsync(id => CanvasItem.Create(id, type, type.ToString(), CanvasRect.Create(0, 0, 500, 400), StorageMode.Inline, _clock.UtcNow, textContent: new CalendarElementCore().Save()));
        T card = Assert.IsType<T>(_harness.Board.Items.Single());
        card.UseClock(_clock, Cet, new CultureInfo("en-US", useUserOverride: false), _feed);
        return (pad, card);
    }

    private static async Task ShowAsync(CalendarCardViewModel card, CalendarElementData show)
    {
        card.ShowRemindersAndTasks = show.ShowRemindersAndTasks;
        card.ShowOtherCards = show.ShowOtherCards;
        card.ShowOutlook = show.ShowOutlook;
        await Task.Delay(50);
        await card.LoadOutlookAsync(false);
        for (int i = 0; i < 40; i++)
        {
            await card.LoadSharedAsync();
            await Task.Delay(10);
        }
    }

    private static async Task Run(System.Windows.Input.ICommand command, object? parameter = null)
    {
        await ((AsyncRelayCommand)command).ExecuteAsync(parameter);
    }

    private sealed class PickedFile : IElementFilePicker
    {
        public string? Path { get; set; }

        public string? Saved { get; private set; }

        public string? PickSaveFile(string title, string filter, string suggestedFileName) => Saved = Path;

        public string? PickOpenFile(string title, string filter) => Path;
    }

    private sealed class FakeOutlookPort : IOutlookCalendarPort
    {
        public List<bool> Asked { get; } = [];

        public OutlookState State { get; set; } = OutlookState.Ok;

        public IReadOnlyList<OutlookAppointment> Appointments { get; set; } = [];

        public Task<OutlookResult<IReadOnlyList<OutlookAppointment>>> GetAppointmentsAsync(DateTime from, DateTime to, bool mayStart, CancellationToken ct = default)
        {
            Asked.Add(mayStart);
            return Task.FromResult(State == OutlookState.Ok ? new OutlookResult<IReadOnlyList<OutlookAppointment>>(State, Appointments) : new(State));
        }

        public Task<OutlookResult<bool>> AddAsync(CalendarEvent happening, TimeZoneInfo zone, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
