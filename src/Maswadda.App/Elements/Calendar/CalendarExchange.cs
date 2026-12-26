using System.IO;
using System.Text;
using Maswadda.App.ViewModels;
using Maswadda.Application.Calendar;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>What Calendar, Agenda and Reminder cards share for calendar files and for "Add to Outlook".</summary>
internal static class CalendarExchange
{
    public static bool IsOutlookOn(IServiceProvider? services) => Get<CalendarFeedService>(services)?.IsOutlookOn == true;

    /// <summary>The event with the values of its {{names}}, as every copy of a card has them; names of secrets stay.</summary>
    public static CalendarEvent Filled(CalendarEvent happening, CanvasItemViewModel card, Guid? pad = null) => happening with
    {
        Title = card.Filled(happening.Title, pad),
        Place = happening.Place is null ? null : card.Filled(happening.Place, pad),
        Note = happening.Note is null ? null : card.Filled(happening.Note, pad)
    };

    /// <summary>Asks where to save and writes the events as an .ics file.</summary>
    public static async Task<bool> SaveAsync(IReadOnlyList<CalendarEvent> events, string name, IServiceProvider? services, INotificationCenter notifications, TimeZoneInfo? zone = null)
    {
        if (events.Count == 0)
        {
            notifications.Publish("Nothing to export", "There are no events to put in the file.", ToastSeverity.Info, NotificationCategory.Feature);
            return false;
        }

        string safeName = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim(' ', '.');
        IElementFilePicker picker = Get<IElementFilePicker>(services) ?? WpfElementFilePicker.Instance;
        if (picker.PickSaveFile("Export calendar file", IcsCalendar.FileFilter, $"{(safeName.Length == 0 ? "Calendar" : safeName)}.ics") is not { } path)
        {
            return false;
        }

        DateTimeOffset now = (Get<IDateTimeProvider>(services) ?? ElementAppServicesRegistration.SystemClock).UtcNow;
        try
        {
            await Task.Run(() => File.WriteAllText(path, IcsCalendar.Write(events, now, zone ?? TimeZoneInfo.Local), new UTF8Encoding(false)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notifications.Publish("Export failed", ex.Message, ToastSeverity.Warning, NotificationCategory.Feature);
            return false;
        }

        notifications.Publish("Exported", $"{events.Count:N0} {(events.Count == 1 ? "event" : "events")} saved to {Path.GetFileName(path)}.", ToastSeverity.Success, NotificationCategory.Feature);
        return true;
    }

    public static async Task AddToOutlookAsync(CalendarEvent happening, TimeZoneInfo zone, IServiceProvider? services, INotificationCenter notifications)
    {
        if (!IsOutlookOn(services) || Get<IOutlookCalendarPort>(services) is not { } outlook)
        {
            return;
        }

        OutlookResult<bool> result = await outlook.AddAsync(happening, zone);
        if (result.IsOk)
        {
            notifications.Publish("Added to Outlook", $"\"{happening.ShownTitle}\" is in your own calendar. Nothing was sent to anyone.", ToastSeverity.Success, NotificationCategory.Feature);
        }
        else
        {
            string more = result.State == OutlookState.TimedOut ? " Check your calendar first: the appointment may still have been added." : string.Empty;
            notifications.Publish("Not added to Outlook", result.Message + more, ToastSeverity.Warning, NotificationCategory.Feature);
        }
    }

    private static T? Get<T>(IServiceProvider? services)
        where T : class => services?.GetService(typeof(T)) as T;
}
