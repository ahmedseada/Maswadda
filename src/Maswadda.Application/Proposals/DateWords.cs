using System.Globalization;
using System.Text.RegularExpressions;
using Maswadda.Application.Study;

namespace Maswadda.Application.Proposals;

/// <summary>A date read from words, and whether the words name a time.</summary>
public readonly record struct ReadDate(DateTime Value, bool HasTime);

/// <summary>
/// Turns the date words of a note, English or Arabic ("by Thursday", "الخميس القادم الساعة 5"), into a date with plain
/// rules. What is not clear ("next week", "Monday or Tuesday", "3/4") gives none: a wrong date is worse than an empty one.
/// </summary>
public static partial class DateWords
{
    private const string Hour = @"(?<h>1?\d|2[0-3])(?:h(?<m>[0-5]\d))?";
    private const string Morning = "a ?m|in the morning|morning|صباحا|الصبح|ص";
    private const string Evening = "p ?m|in the (?:afternoon|evening)|afternoon|evening|at night|مساء|المساء|بالليل|ليلا|عصرا|العصر|المغرب|العشاء|بعد الظهر|ظهرا|الظهر|م";
    private const string Count = @"\d{1,2}|an?|one|two|three|four|five|six|seven|eight|nine|ten|ثلاث|ثلاثه|اربع|اربعه|خمس|خمسه|ست|سته|سبع|سبعه|عشره";

    private static readonly Dictionary<string, int> Numbers = new()
    {
        ["a"] = 1, ["an"] = 1, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10,
        ["ثلاث"] = 3, ["ثلاثه"] = 3, ["اربع"] = 4, ["اربعه"] = 4, ["خمس"] = 5, ["خمسه"] = 5, ["ست"] = 6, ["سته"] = 6, ["سبع"] = 7, ["سبعه"] = 7, ["عشره"] = 10
    };

    private static readonly (string Words, DayOfWeek Day)[] Weekdays =
    [
        ("sundays?|sun|(?:ال|لل)ا?حد", DayOfWeek.Sunday),
        ("mondays?|mon|(?:ال|لل)اثنين|(?:ال|لل)اتنين", DayOfWeek.Monday),
        ("tuesdays?|tues?|(?:ال|لل)ثلاثاء|(?:ال|لل)ثلاثا|(?:ال|لل)تلات", DayOfWeek.Tuesday),
        ("wednesdays?|wed|(?:ال|لل)اربعاء|(?:ال|لل)اربعا|(?:ال|لل)اربع", DayOfWeek.Wednesday),
        ("thursdays?|thurs?|thu|(?:ال|لل)خميس", DayOfWeek.Thursday),
        ("fridays?|fri|(?:ال|لل)جمعه", DayOfWeek.Friday),
        ("saturdays?|sat|(?:ال|لل)سبت", DayOfWeek.Saturday)
    ];

    private static readonly string[] Months =
    [
        "january|jan|يناير|كانون الثاني", "february|feb|فبراير|شباط", "march|mar|مارس|اذار", "april|apr|ابريل|نيسان", "may|مايو|ايار", "june|jun|يونيو|يونيه|حزيران",
        "july|jul|يوليو|يوليه|تموز", "august|aug|اغسطس|اب", "september|sept?|سبتمبر|ايلول", "october|oct|اكتوبر|تشرين الاول", "november|nov|نوفمبر|تشرين الثاني",
        "december|dec|ديسمبر|كانون الاول"
    ];

    /// <summary>The date <paramref name="words"/> name, seen from <paramref name="now"/> (local time); null when that is not clear.</summary>
    public static ReadDate? Read(string? words, DateTime now)
    {
        // "17:30" and "31/12/2026" keep their signs as letters: the normal form turns signs into spaces.
        string text = InSigns().Replace(Clock().Replace(Digits(words), "${h}h${m}"), m => string.Join('x', m.Value.Split('/', '-').Select(p => p.Trim())));
        text = $" {StudyText.Normalize(text)} ";
        if (Unclear().IsMatch(text))
        {
            return null;
        }

        DateTime today = now.Date;
        DateTime? calendar = TakeCalendarDate(ref text, today, out bool wrong);
        TimeSpan? time = TakeTime(ref text, out bool twice);
        if (wrong || twice)
        {
            return null;
        }

        if (calendar is { } named)
        {
            // "Thursday 31 December" must agree with itself.
            List<DayOfWeek> days = NamedDays(text);
            return days.Count > 1 || (days.Count == 1 && days[0] != named.DayOfWeek) ? null : With(named, time);
        }

        var found = new HashSet<DateTime>();
        foreach (Match match in InSoMany().Matches(text))
        {
            int days = match.Groups["pair"].Success ? 2 : !match.Groups["n"].Success ? 1 : NumberOf(match.Groups["n"].Value);
            found.Add(today.AddDays(days * (match.Groups["week"].Success ? 7 : 1)));
        }

        text = InSoMany().Replace(text, " ");
        AddWhen(DayAfterTomorrow(), 2);
        AddWhen(Tomorrow(), 1);
        AddWhen(Today(), 0);
        if (EndOfMonth().IsMatch(text))
        {
            found.Add(new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)));
        }

        foreach (DayOfWeek day in NamedDays(text))
        {
            int ahead = ((int)day - (int)today.DayOfWeek + 7) % 7;
            found.Add(today.AddDays(ahead == 0 ? 7 : ahead));
        }

        return found.Count == 1 ? With(found.Single(), time) : null;

        void AddWhen(Regex rule, int days)
        {
            if (rule.IsMatch(text))
            {
                found.Add(today.AddDays(days));
                text = rule.Replace(text, " ");
            }
        }
    }

    /// <summary>Whether the words name a time that is over ("yesterday", "الخميس الماضي").</summary>
    public static bool IsOver(string? words) => Over().IsMatch($" {StudyText.Normalize(words)} ");

    private static ReadDate With(DateTime day, TimeSpan? time) => new(day + (time ?? TimeSpan.Zero), time is not null);

    private static TimeSpan? TakeTime(ref string text, out bool twice)
    {
        MatchCollection matches = TimeOfDay().Matches(text);
        twice = matches.Count > 1;
        if (matches.Count != 1)
        {
            return null;
        }

        Match match = matches[0];
        text = text.Remove(match.Index, match.Length).Insert(match.Index, " ");
        int hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
        int minute = match.Groups["m"].Success ? int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        if (match.Groups["am"].Success || MorningWords().IsMatch(text))
        {
            hour = hour == 12 ? 0 : hour;
        }
        else if (hour < 12 && (match.Groups["pm"].Success || EveningWords().IsMatch(text) || hour is >= 1 and <= 6))
        {
            hour += 12; // "at 5" in a note is the afternoon
        }

        return new TimeSpan(hour, minute, 0);
    }

    // A day with a month: "31 December", "2026-12-31", "31/12". wrong: written like one, but not clear or not a date.
    private static DateTime? TakeCalendarDate(ref string text, DateTime today, out bool wrong)
    {
        bool arabic = text.Any(c => c is >= '\u0600' and <= '\u06FF');
        var found = new HashSet<DateTime?>();
        foreach (Match match in InDigits().Matches(text))
        {
            text = text.Replace(match.Value, " ", StringComparison.Ordinal);
            int[] parts = [.. match.Value.Trim().Split('x').Select(p => int.Parse(p, CultureInfo.InvariantCulture))];
            if (parts[0] > 31)
            {
                found.Add(parts.Length == 3 ? DateOf(parts[0], parts[1], parts[2], today) : null);
                continue;
            }

            int? year = parts.Length < 3 ? null : parts[2] < 100 ? 2000 + parts[2] : parts[2];
            bool dayFirst = arabic || parts[0] > 12 || parts[0] == parts[1];
            bool monthFirst = !dayFirst && parts[1] > 12;
            found.Add(dayFirst ? DateOf(year, parts[1], parts[0], today) : monthFirst ? DateOf(year, parts[0], parts[1], today) : null);
        }

        for (int month = 1; month <= 12; month++)
        {
            string name = $"(?:{Months[month - 1]})";
            foreach (Match match in Regex.Matches(text, $@"(?<= )(?:(?<d>\d{{1,2}})(?:st|nd|rd|th)?(?: of)? {name}|{name} (?:the )?(?<d>\d{{1,2}})(?:st|nd|rd|th)?)(?: (?<y>20\d\d))?(?= )"))
            {
                text = text.Replace(match.Value, " ", StringComparison.Ordinal);
                int? year = match.Groups["y"].Success ? int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture) : null;
                found.Add(DateOf(year, month, int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture), today));
            }
        }

        wrong = found.Count > 1 || found.Contains(null);
        return wrong ? null : found.SingleOrDefault();
    }

    // Without a year, the next such day.
    private static DateTime? DateOf(int? year, int month, int day, DateTime today)
    {
        if (month is < 1 or > 12 || day < 1 || year is < 2000 or > 2100)
        {
            return null;
        }

        for (int y = year ?? today.Year; y <= (year ?? today.Year + 1); y++)
        {
            if (day <= DateTime.DaysInMonth(y, month) && (year is not null || new DateTime(y, month, day) >= today))
            {
                return new DateTime(y, month, day);
            }
        }

        return null;
    }

    private static List<DayOfWeek> NamedDays(string text) =>
        [.. Weekdays.Where(w => Regex.IsMatch(text, $"(?<= )[وفبك]?(?:{w.Words})(?= )")).Select(w => w.Day)];

    private static int NumberOf(string word) => Numbers.TryGetValue(word, out int number) ? number : int.Parse(word, CultureInfo.InvariantCulture);

    private static string Digits(string? words) =>
        string.Concat((words ?? string.Empty).Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c));

    [GeneratedRegex(@"(?<!\d)(?<h>\d{1,2}):(?<m>\d{2})(?!\d)")]
    private static partial Regex Clock();

    [GeneratedRegex(@"(?<!\d)\d{1,4} ?[/\-] ?\d{1,2}(?: ?[/\-] ?\d{1,4})?(?!\d)")]
    private static partial Regex InSigns();

    [GeneratedRegex(@"(?<= )\d{1,4}x\d{1,2}(?:x\d{1,4})?(?= )")]
    private static partial Regex InDigits();

    [GeneratedRegex(@"(?<= )(?:last|ago|yesterday|الماضي|الماضيه|السابق|امس|مبارح|امبارح)(?= )")]
    private static partial Regex Over();

    [GeneratedRegex(@"(?<= )(?:last|ago|yesterday|weekend|or|between|after(?! tomorrow)|sometime|next (?:week|month|year)|this (?:week|month|year)|every|each|الماضي|الماضيه|السابق|امس|او|كل|(?:الاسبوع|الشهر|السنه|العام) (?:القادم|القادمه|المقبل|المقبله|الجاي|الجايه)|بعد (?!الظهر)(?:ال|عيد)\p{L}+)(?= )")]
    private static partial Regex Unclear();

    [GeneratedRegex(@"(?<= )(?:(?:at|by|around|الساعه|ساعه|بالساعه) " + Hour + "(?: (?:(?<am>" + Morning + ")|(?<pm>" + Evening + @")))?|" + Hour + " ?(?:(?<am>" + Morning + ")|(?<pm>" + Evening + @"))|(?<h>1?\d|2[0-3])h(?<m>[0-5]\d))(?= )")]
    private static partial Regex TimeOfDay();

    [GeneratedRegex(@"(?<= )(?:morning|صباحا|الصبح|صباح)(?= )")]
    private static partial Regex MorningWords();

    [GeneratedRegex(@"(?<= )(?:afternoon|evening|night|tonight|مساء|المساء|بالليل|ليلا|عصرا|العصر|المغرب|العشاء|الليله)(?= )")]
    private static partial Regex EveningWords();

    [GeneratedRegex(@"(?<= )(?:(?:in|within|بعد|خلال) (?:(?:(?<n>" + Count + @") (?:days?|(?<week>weeks?)|يوم|ايام|(?<week>اسبوع|اسابيع)))|(?<pair>يومين|(?<week>اسبوعين))|يوم|(?<week>اسبوع))|(?<n>" + Count + @") (?:days?|(?<week>weeks?)) from (?:now|today))(?= )")]
    private static partial Regex InSoMany();

    [GeneratedRegex(@"(?<= )(?:the )?(?:day after tomorrow|بعد (?:غد|غدا|بكره|بكرا))(?= )")]
    private static partial Regex DayAfterTomorrow();

    [GeneratedRegex(@"(?<= )(?:tomorrow|[ول]?غدا?|[ول]?بكر[هاة])(?= )")]
    private static partial Regex Tomorrow();

    [GeneratedRegex(@"(?<= )(?:today|tonight|this (?:morning|afternoon|evening)|اليوم|النهارده|الليله|هذا المساء)(?= )")]
    private static partial Regex Today();

    [GeneratedRegex(@"(?<= )(?:(?:the )?end of (?:the |this )?month|(?:نهايه|اخر) (?:هذا )?الشهر)(?= )")]
    private static partial Regex EndOfMonth();
}
