using System.Globalization;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Timer: its setup as one line ("Countdown 10:00", "Pomodoro 25 min / 5 min", "Stopwatch"). A line with
/// a duration ("25 min", "1h 30m", "10:00") becomes a countdown.
/// </summary>
public sealed partial class TimerElementCore : IConvertibleElementCore<TimerElementCore>
{
    public static TimerElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored, context.Clock);

    public ElementContent ToContent() => new([new ParagraphBlock(DescribeMode())])
    {
        Omissions = Data.Status == TimerStatus.Idle ? [] : ["The running time is not kept (the new card starts fresh)."]
    };

    public static ContentImport<TimerElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        if (content.IsSensitive)
        {
            return ContentImport<TimerElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        IReadOnlyList<string> lines = content.PlainLines();
        if (lines.Count != 1)
        {
            return ContentImport<TimerElementCore>.Reject("Needs one line with a duration, such as \"25 min\".");
        }

        string line = lines[0].Trim();
        var core = new TimerElementCore(null, context.Clock);
        if (line.StartsWith("Stopwatch", StringComparison.OrdinalIgnoreCase))
        {
            core.SetMode(TimerMode.Stopwatch);
            return ContentImport<TimerElementCore>.Accept(core, suggestedTitle: content.Title);
        }

        Match pomodoro = PomodoroLine().Match(line);
        if (pomodoro.Success && TryParseDuration(pomodoro.Groups["focus"].Value, out TimeSpan focus) &&
            TryParseDuration(pomodoro.Groups["break"].Value, out TimeSpan pause))
        {
            core.SetPomodoro(focus, pause);
            return ContentImport<TimerElementCore>.Accept(core, suggestedTitle: content.Title);
        }

        string rest = line.StartsWith("Countdown", StringComparison.OrdinalIgnoreCase) ? line["Countdown".Length..] : line;
        if (!TryParseDuration(rest, out TimeSpan duration))
        {
            return ContentImport<TimerElementCore>.Reject("Needs a duration, such as \"25 min\", \"1h 30m\" or \"10:00\".");
        }

        core.SetCountdown(duration);
        return ContentImport<TimerElementCore>.Accept(core, suggestedTitle: content.Title);
    }

    /// <summary>Reads "25", "25 min", "90s", "1h 30m", "1:30:00" or "10:00" (minutes:seconds).</summary>
    public static bool TryParseDuration(string? text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        string value = (text ?? string.Empty).Trim().TrimEnd('.');
        if (value.Length == 0)
        {
            return false;
        }

        Match clock = ClockDuration().Match(value);
        if (clock.Success)
        {
            int a = int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture);
            int b = int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture);
            duration = clock.Groups[3].Success
                ? new TimeSpan(a, b, int.Parse(clock.Groups[3].Value, CultureInfo.InvariantCulture))
                : new TimeSpan(0, a, b);
        }
        else
        {
            MatchCollection parts = UnitDuration().Matches(value);
            if (parts.Count == 0 || UnitDuration().Replace(value, string.Empty).Trim().Length > 0)
            {
                return false;
            }

            foreach (Match part in parts)
            {
                double amount = double.Parse(part.Groups["n"].Value, CultureInfo.InvariantCulture);
                string unit = part.Groups["u"].Value.ToLowerInvariant();
                duration += unit.StartsWith('h') ? TimeSpan.FromHours(amount)
                    : unit.StartsWith('s') ? TimeSpan.FromSeconds(amount)
                    : TimeSpan.FromMinutes(amount);
            }
        }

        return duration > TimeSpan.Zero && duration.TotalSeconds <= MaxDurationSeconds;
    }

    [GeneratedRegex(@"^Pomodoro\s+(?<focus>.+?)\s*/\s*(?<break>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PomodoroLine();

    [GeneratedRegex(@"^(\d{1,2}):(\d{2})(?::(\d{2}))?$")]
    private static partial Regex ClockDuration();

    [GeneratedRegex(@"(?<n>\d+(?:\.\d+)?)\s*(?<u>hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnitDuration();
}
