using System.Globalization;
using System.Text;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.MyWeek;

/// <summary>The report as a Markdown card, in Arabic or English, and as the plain facts given to the model.</summary>
public static class WeekReportText
{
    private const int MaxLines = 12;
    private const string EnglishTitle = "My week: ";
    private const string ArabicTitle = "أسبوعي: ";

    /// <summary>True for a card this feature made, so one week does not list the last one.</summary>
    public static bool IsReport(CanvasItem card) =>
        card.ItemType == CanvasItemType.Code
        && (card.Title.StartsWith(EnglishTitle, StringComparison.Ordinal) || card.Title.StartsWith(ArabicTitle, StringComparison.Ordinal));

    public static string TitleOf(WeekReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        CultureInfo culture = CultureInfo.GetCultureInfo(report.IsArabic ? "ar-EG" : "en-GB");
        return $"{(report.IsArabic ? ArabicTitle : EnglishTitle)}{report.From.LocalDateTime.ToString("d MMM", culture)} – {report.To.LocalDateTime.ToString("d MMM", culture)}";
    }

    /// <summary>The card: <paramref name="summary"/>, or <paramref name="note"/> in its place, then the lists with links to the cards.</summary>
    public static string ToMarkdown(WeekReport report, string? summary, string? note)
    {
        ArgumentNullException.ThrowIfNull(report);
        bool arabic = report.IsArabic;
        var text = new StringBuilder();
        var links = new List<Guid>();
        var addresses = new StringBuilder();
        text.Append(string.IsNullOrWhiteSpace(summary) ? $"*{Escape(note ?? string.Empty)}*" : summary.Trim()).Append("\n\n");
        List(arabic ? "القرارات" : "Decisions", report.Decisions);
        List(arabic ? "مهام اكتملت (في بطاقات تغيّرت هذا الأسبوع)" : "Finished tasks (on cards changed this week)", report.Finished);
        List(arabic ? "مهام مفتوحة (في بطاقات تغيّرت هذا الأسبوع)" : "Open tasks (on cards changed this week)", report.Open);
        if (report.OlderOpenTasks > 0)
        {
            text.Append(arabic ? $"مهام مفتوحة أخرى في بطاقات أقدم: {report.OlderOpenTasks}" : $"Open tasks on older cards: {report.OlderOpenTasks}").Append("\n\n");
        }

        List(arabic ? "بطاقات جديدة أو تغيّرت" : "New or changed cards", report.Changed);
        return text.Append(addresses).ToString().TrimEnd();

        void List(string heading, IReadOnlyList<WeekEntry> entries)
        {
            if (entries.Count == 0)
            {
                return;
            }

            text.Append("## ").Append(heading).Append('\n');
            foreach (WeekEntry entry in entries.Take(MaxLines))
            {
                int number = links.IndexOf(entry.ItemId) + 1;
                if (number == 0)
                {
                    links.Add(entry.ItemId);
                    number = links.Count;
                    addresses.Append('[').Append(number).Append("]: ").Append(CardLink.To(entry.BoardId, entry.ItemId)).Append('\n');
                }

                text.Append("- [").Append(Escape(entry.Text)).Append("][").Append(number).Append("] · ").Append(Escape(entry.BoardTitle)).Append('\n');
            }

            if (entries.Count > MaxLines)
            {
                text.Append("- ").Append(arabic ? $"و{entries.Count - MaxLines} أخرى" : $"and {entries.Count - MaxLines} more").Append('\n');
            }

            text.Append('\n');
        }
    }

    /// <summary>What the model may write about: the same lines as the lists, without links.</summary>
    public static string ToFacts(WeekReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        List("Decisions made", report.Decisions);
        List("Tasks finished", report.Finished);
        List("Tasks still open", report.Open);
        List("Cards added or changed", report.Changed);
        return text.ToString().TrimEnd();

        void List(string heading, IReadOnlyList<WeekEntry> entries)
        {
            text.Append(heading).Append(" (").Append(entries.Count).Append("):\n");
            foreach (WeekEntry entry in entries.Take(MaxLines))
            {
                text.Append("- ").Append(entry.Text).Append(" [").Append(entry.BoardTitle).Append("]\n");
            }
        }
    }

    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\\' or '[' or ']' or '*' or '_' or '`' or '<' or '>' or '|' or '~')
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }
}
