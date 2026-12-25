using System.Runtime.InteropServices;
using Maswadda.Infrastructure.Outlook;
using Maswadda.Tests.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Calendar;

/// <summary>Plain objects in the shape of Outlook's object model, so no test can ever reach the real Outlook.</summary>
public sealed class FakeOutlookProgram : IOutlookProgram
{
    public bool IsInstalled { get; set; } = true;

    public bool IsRunning { get; set; } = true;

    public int Connections { get; private set; }

    public Func<object>? OnConnect { get; set; }

    public FakeOutlookApplication Application { get; } = new();

    public object Connect()
    {
        Connections++;
        return OnConnect?.Invoke() ?? Application;
    }

    public OutlookSession Session(TimeSpan? turn = null) => new(this, NullLogger<OutlookSession>.Instance, turn ?? TimeSpan.FromMilliseconds(100));
}

public sealed class FakeOutlookApplication
{
    public FakeOutlookNamespace Space { get; } = new();

    public List<FakeAppointment> Created { get; } = [];

    public FakeOutlookNamespace GetNamespace(string name) => name == "MAPI" ? Space : throw new COMException();

    public FakeAppointment CreateItem(int kind)
    {
        Assert.Equal(1, kind);
        var item = new FakeAppointment();
        Created.Add(item);
        return item;
    }
}

public sealed class FakeOutlookNamespace
{
    public Dictionary<int, FakeOutlookFolder> Defaults { get; } = new() { [9] = new FakeOutlookFolder() };

    public int FailWith { get; set; }

    public FakeMailFolder? Mail { get; set; }

    public object GetDefaultFolder(int kind) => FailWith != 0 ? throw new COMException("x", FailWith) : kind == 6 ? Mail! : Defaults[kind];

    public FakeList Stores { get; } = new();

    /// <summary>What GetFolderFromID and GetItemFromID know, by "id|store".</summary>
    public Dictionary<string, object> ById { get; } = [];

    public object GetFolderFromID(string id, string store) => Known(id, store);

    public object GetItemFromID(string id, string store) => Known(id, store);

    private object Known(string id, string store) => ById.TryGetValue($"{id}|{store}", out object? value) ? value : throw new COMException("x", unchecked((int)0x8004010F));
}

public sealed class FakeOutlookFolder
{
    public FakeAppointments Items { get; } = new();

    public bool Displayed { get; private set; }

    public void Display() => Displayed = true;
}

/// <summary>Gives nothing useful unless sorted, then asked for recurrences, then filtered: the order Outlook needs.</summary>
public sealed class FakeAppointments
{
    private int _index;

    public List<FakeAppointment> All { get; } = [];

    public List<string> Calls { get; } = [];

    public bool IncludeRecurrences
    {
        set => Calls.Add($"recurrences {value}");
    }

    public void Sort(string property) => Calls.Add($"sort {property}");

    public FakeAppointments Restrict(string filter)
    {
        Calls.Add($"filter {filter}");
        return this;
    }

    public FakeAppointment? GetFirst()
    {
        _index = 0;
        return All.FirstOrDefault();
    }

    public FakeAppointment? GetNext() => ++_index < All.Count ? All[_index] : null;
}

public sealed class FakeAppointment
{
    public string? Subject { get; set; }

    public DateTime Start { get; set; }

    public DateTime End { get; set; }

    public bool AllDayEvent { get; set; }

    public bool IsRecurring { get; set; }

    public string? Location { get; set; }

    public string? Body { get; set; }

    public bool ReminderSet { get; set; }

    public int ReminderMinutesBeforeStart { get; set; }

    public int Saves { get; private set; }

    public FakePattern? Pattern { get; private set; }

    public FakePattern GetRecurrencePattern() => Pattern ??= new FakePattern();

    public void Save() => Saves++;
}

public sealed class FakePattern
{
    public int RecurrenceType { get; set; } = -1;

    public int DayOfWeekMask { get; set; }

    public int DayOfMonth { get; set; }

    public DateTime PatternStartDate { get; set; }

    public bool NoEndDate { get; set; }
}
