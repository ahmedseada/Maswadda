namespace Maswadda.Application.Outlook;

/// <summary>How a call to classic Outlook ended.</summary>
public enum OutlookState
{
    Ok = 0,

    /// <summary>Classic Outlook is not on this PC. The new Outlook app has no interface for other programs.</summary>
    NotInstalled = 1,

    /// <summary>Outlook is closed, and the user has not asked to open it.</summary>
    NotRunning = 2,

    /// <summary>Outlook answered, but has no usable profile or mailbox.</summary>
    NoProfile = 3,

    /// <summary>The user or a policy said no to Outlook's security question.</summary>
    Refused = 4,

    /// <summary>An earlier call still waits for Outlook.</summary>
    Busy = 5,
    TimedOut = 6,
    Failed = 7,

    /// <summary>The folder or message is no longer where it was.</summary>
    NotFound = 8
}

/// <summary>What Outlook answered. <see cref="Value"/> is set only when <see cref="State"/> is Ok.</summary>
public sealed record OutlookResult<T>(OutlookState State, T? Value = default)
{
    public bool IsOk => State == OutlookState.Ok;

    /// <summary>What to tell the user; empty when it worked.</summary>
    public string Message => State switch
    {
        OutlookState.Ok => string.Empty,
        OutlookState.NotInstalled => "Classic Outlook is not on this PC. The new Outlook app has no way for other programs to read it.",
        OutlookState.NotRunning => "Outlook is closed.",
        OutlookState.NoProfile => "Outlook has no account set up, or its mailbox can't be opened. Open Outlook once and try again.",
        OutlookState.Refused => "Outlook did not allow Maswadda to read this. You can allow it when Outlook asks, or in Outlook's Trust Center under Programmatic Access.",
        OutlookState.Busy => "Outlook has not answered the last request yet. Look for a question from Outlook behind other windows.",
        OutlookState.TimedOut => "Outlook did not answer in time. Look for a question from Outlook behind other windows, then try again.",
        OutlookState.NotFound => "This is no longer in Outlook: it was moved or deleted.",
        _ => "Outlook could not do this. Try again when Outlook is ready."
    };
}

/// <summary>An appointment as shown. It is held in memory only: never stored and never logged.</summary>
public sealed record OutlookAppointment(string Subject, DateTime Start, DateTime End, bool IsAllDay, string Place, bool Repeats);

/// <summary>
/// The calendar of classic Outlook. Reading changes nothing. Adding makes an appointment in the user's own calendar,
/// without other people, so nothing is ever sent.
/// </summary>
public interface IOutlookCalendarPort
{
    /// <summary>The appointments that touch the range, in this PC's local time.</summary>
    /// <param name="mayStart">True only when the user clicked to open Outlook; otherwise a closed Outlook stays closed.</param>
    Task<OutlookResult<IReadOnlyList<OutlookAppointment>>> GetAppointmentsAsync(DateTime from, DateTime to, bool mayStart, CancellationToken ct = default);

    /// <summary>Adds the event to the user's calendar. Called only by the user's click, so Outlook may start.</summary>
    Task<OutlookResult<bool>> AddAsync(Calendar.CalendarEvent happening, TimeZoneInfo zone, CancellationToken ct = default);
}
