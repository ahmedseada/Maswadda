using System.Diagnostics.Eventing.Reader;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

internal sealed record WindowsEvent(DateTimeOffset At, string Source, int Id, bool IsError, int ProcessId, string Text)
{
    /// <summary>Written by the services of IIS, not by the app or its process.</summary>
    public bool IsOfIis => Source is "Microsoft-Windows-WAS" or "WAS" or "Microsoft-Windows-IIS-W3SVC" or "W3SVC";
}

internal interface IWindowsEvents
{
    /// <summary>The events of IIS, its ASP.NET Core module and .NET, newest first; at most <paramref name="most"/> of each log.</summary>
    IReadOnlyList<WindowsEvent> Read(TimeSpan age, int most);
}

internal sealed class WindowsEvents : IWindowsEvents
{
    private static readonly (string Log, string[] Sources)[] Logs =
    [
        ("System", ["Microsoft-Windows-WAS", "WAS", "Microsoft-Windows-IIS-W3SVC", "W3SVC"]),
        ("Application", ["IIS AspNetCore Module V2", "IIS AspNetCore Module", ".NET Runtime", "Application Error", "Microsoft-Windows-IIS-W3SVC-WP"])
    ];

    public IReadOnlyList<WindowsEvent> Read(TimeSpan age, int most)
    {
        List<WindowsEvent> all = [];
        foreach ((string log, string[] sources) in Logs)
        {
            // Windows picks them itself, so nothing else is read.
            string query = $"*[System[({string.Join(" or ", sources.Select(s => $"Provider[@Name='{s}']"))}) and TimeCreated[timediff(@SystemTime) <= {(long)age.TotalMilliseconds}]]]";
            try
            {
                using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true, TolerateQueryErrors = true });
                for (int i = 0; i < most && reader.ReadEvent() is { } found; i++)
                {
                    using (found)
                    {
                        all.Add(new WindowsEvent(found.TimeCreated is { } at ? new DateTimeOffset(at) : default, found.ProviderName ?? string.Empty, found.Id, found.Level is 1 or 2, found.ProcessId ?? 0, TextOf(found)));
                    }
                }
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Without this log there is still the other one, and the app's own output.
            }
        }

        return [.. all.OrderByDescending(e => e.At)];
    }

    private static string TextOf(EventRecord found)
    {
        string? text = null;
        try
        {
            text = found.FormatDescription();
        }
        catch (EventLogException)
        {
            // The program that knows its text is not installed any more.
        }

        text = string.IsNullOrWhiteSpace(text) ? string.Join(" ", found.Properties.Select(p => p.Value as string).OfType<string>()) : text;
        text = text.ReplaceLineEndings("\n").Trim();
        return $"{(text.Length > 8000 ? text[..8000] : text)} ({found.ProviderName} {found.Id})";
    }
}
