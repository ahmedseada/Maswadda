using System.Windows;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;

namespace Maswadda.App.Proposals;

/// <summary>One text of a proposal that the user can change.</summary>
public sealed class ProposalField(string label, string? text, bool isMultiline = false) : ObservableObject
{
    private string _text = text ?? string.Empty;

    /// <summary>What it is ("Who"); shown in front of it unless it is the item's only field.</summary>
    public string Label { get; } = label;

    public bool IsMultiline { get; } = isMultiline;

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Direction));
            }
        }
    }

    public string Value => Text.Trim();

    public FlowDirection Direction => TextDirectionRules.IsPrimarilyArabic(Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}

/// <summary>The date of a proposal, empty until it is clear or the user picks one.</summary>
/// <param name="words">The note's own words for it, shown beside it.</param>
public sealed class ProposalDate(DateTime? date, bool hasTime, string? words) : ObservableObject
{
    private DateTime? _day = date?.Date;
    private string _timeText = date is { } d && hasTime ? d.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    public string? Words { get; } = string.IsNullOrWhiteSpace(words) ? null : $"“{words}”";

    public DateTime? Day
    {
        get => _day;
        set => SetProperty(ref _day, value?.Date);
    }

    /// <summary>The time of day as typed; empty when the note names none.</summary>
    public string TimeText
    {
        get => _timeText;
        set => SetProperty(ref _timeText, value ?? string.Empty);
    }

    public bool IsTimeReadable => string.IsNullOrWhiteSpace(TimeText) || ReminderElementViewModel.TryParseTime(TimeText, out _);

    /// <summary>The time typed, or null.</summary>
    public TimeSpan? Time => ReminderElementViewModel.TryParseTime(TimeText, out TimeSpan time) ? time : null;

    /// <summary>"Thu 24 Dec 2026" or "Thu 24 Dec 2026 17:00"; null without a day.</summary>
    public string? Display => Day is not { } day
        ? null
        : (day + (Time ?? TimeSpan.Zero)).ToString(Time is null ? "ddd d MMM yyyy" : "ddd d MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>One proposed thing: a tick, its texts, and maybe a date.</summary>
public sealed class ProposalItem : ObservableObject
{
    private bool _isTicked = true;

    public ProposalItem(IReadOnlyList<ProposalField> fields, ProposalDate? date = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        Fields = fields;
        Date = date;
    }

    /// <summary>Its kind ("Decision"), or null when all are the same.</summary>
    public string? Badge { get; init; }

    /// <summary>Where it comes from ("12:34"), or null.</summary>
    public string? Source { get; init; }

    /// <summary>What the feature needs to make it.</summary>
    public object? Tag { get; init; }

    public IReadOnlyList<ProposalField> Fields { get; }

    public ProposalDate? Date { get; }

    public bool HasLabels => Fields.Count > 1;

    public string Text => Fields[0].Value;

    public bool IsTicked
    {
        get => _isTicked;
        set => SetProperty(ref _isTicked, value);
    }

    public string FieldValue(string label) => Fields.FirstOrDefault(f => f.Label == label)?.Value ?? string.Empty;
}

/// <summary>A choice under the list ("Put the page on a new pad").</summary>
public sealed class ProposalOption(string label, bool isOn = false, string? toolTip = null) : ObservableObject
{
    private bool _isOn = isOn;

    public string Label { get; } = label;

    public string? ToolTip { get; } = toolTip;

    public bool IsOn
    {
        get => _isOn;
        set => SetProperty(ref _isOn, value);
    }
}
