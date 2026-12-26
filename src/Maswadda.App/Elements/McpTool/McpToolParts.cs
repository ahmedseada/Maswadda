using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.McpCards;
using Maswadda.Application.Ports;

namespace Maswadda.App.Elements;

/// <summary>One field of the tool on an MCP Tool card. What is typed goes into the card when the field loses the keyboard.</summary>
public sealed class McpFieldViewModel : ObservableObject
{
    private const string Yes = "Yes";
    private const string No = "No";

    private string _text;

    public McpFieldViewModel(McpField field, string text, Func<McpFieldViewModel, IReadOnlyList<ActionDescriptor>> fromCards)
    {
        Field = field;
        _text = text;
        FromCards = new LazyActions(() => fromCards(this));
        IReadOnlyList<string> options = field.Kind == McpFieldKind.YesNo ? [Yes, No] : field.Options;
        Options = field.IsRequired ? options : ["", .. options];
    }

    public McpField Field { get; }

    public string Name => Field.Name.Length == 0 ? "Arguments" : Field.Name;

    public string Label => Field.IsRequired ? Name + " *" : Name;

    public string? ToolTip => string.Join('\n', new[] { Field.Description, Field.IsRequired ? "Required" : string.Empty }.Where(t => t.Length > 0)) is { Length: > 0 } text ? text : null;

    public string Hint => Field.Default.Length > 0 ? Field.Default : Field.Kind switch { McpFieldKind.Json => "JSON", McpFieldKind.Number => "Number", _ => string.Empty };

    public bool IsBox => Field.Kind is McpFieldKind.Text or McpFieldKind.Number or McpFieldKind.Json;

    public bool IsJson => Field.Kind == McpFieldKind.Json;

    public bool IsYesNo => Field is { Kind: McpFieldKind.YesNo, IsRequired: true };

    /// <summary>Also an optional yes/no: its third choice is to send nothing.</summary>
    public bool IsChoice => Field.Kind == McpFieldKind.Choice || Field is { Kind: McpFieldKind.YesNo, IsRequired: false };

    public IReadOnlyList<string> Options { get; }

    /// <summary>The cards joined into this one, asked for when the menu opens.</summary>
    public IEnumerable FromCards { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsYes));
                OnPropertyChanged(nameof(Choice));
            }
        }
    }

    public bool IsYes { get => Text == "true"; set => Text = value ? "true" : "false"; }

    public string? Choice
    {
        get => Field.Kind != McpFieldKind.YesNo ? Text : Text switch { "true" => Yes, "false" => No, _ => string.Empty };
        set
        {
            if (value is not null) // the box sets null while its list changes
            {
                Text = Field.Kind != McpFieldKind.YesNo ? value : value switch { Yes => "true", No => "false", _ => string.Empty };
            }
        }
    }

    private sealed class LazyActions(Func<IReadOnlyList<ActionDescriptor>> actions) : IEnumerable
    {
        public IEnumerator GetEnumerator() => actions().GetEnumerator();
    }
}

/// <summary>A row of the list a tool is chosen from: a tool, or a server that has not been asked for its tools yet.</summary>
public sealed record McpToolChoice(McpRemoteToolInfo? Tool, string Server)
{
    public string Name => Tool?.Name ?? Server;

    public string Detail { get; } = Tool is null ? "Connect to see its tools"
        : string.Join(" · ", new[] { Server, Tool.Description.Split('\n', 2)[0].Trim() }.Where(t => t.Length > 0));

    public bool Fits(string[] words) => words.All(w =>
        Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || Server.Contains(w, StringComparison.CurrentCultureIgnoreCase) ||
        Tool?.Description.Contains(w, StringComparison.CurrentCultureIgnoreCase) == true);
}

/// <summary>An answer made ready to be shown: laying out megabytes at once would hold up the window, so it is cut into small parts.</summary>
public sealed class McpAnswerView
{
    private const int LongestPart = 240;
    private const int LinesOfPart = 3;
    private const int LongestMarkdown = 200_000;

    /// <summary>Reads and formats the answer; not for the window's thread.</summary>
    public McpAnswerView(McpToolAnswer answer, string text)
    {
        Answer = answer;
        Text = text;
        string? json = ApiAnswerText.FormatJson(text);
        Language = json is not null ? "json" : text.Length <= LongestMarkdown && CodeLanguageDetector.LooksLikeMarkdown(text) ? "markdown" : "text";
        Parts = IsMarkdown ? [] : Cut(json ?? text);
    }

    public McpToolAnswer Answer { get; }

    /// <summary>The answer as the tool gave it.</summary>
    public string Text { get; }

    public string Language { get; }

    public bool IsMarkdown => Language == "markdown";

    public bool IsJson => Language == "json";

    /// <summary>
    /// What is shown, except for Markdown: up to three lines each, so that the list can move by whole parts. Only those on the screen are
    /// laid out; moving by pixels would lay out thousands when the user drags far.
    /// </summary>
    public IReadOnlyList<string> Parts { get; }

    private static List<string> Cut(string text)
    {
        List<string> parts = [];
        for (int start = 0; start < text.Length;)
        {
            int longest = Math.Min(start + LongestPart, text.Length), end = -1;
            for (int line = 0, at = start; line < LinesOfPart && at < longest; line++, at = end + 1)
            {
                int found = text.IndexOf('\n', at, longest - at);
                if (found < 0)
                {
                    break;
                }

                end = found;
            }

            int next = end + 1; // a part begins on a line of its own anyway
            if (end < 0)
            {
                end = next = longest < text.Length && char.IsLowSurrogate(text[longest]) ? longest - 1 : longest;
            }

            parts.Add(text[start..end]);
            start = next;
        }

        return parts;
    }
}

/// <summary>The keyboard of the list of tools: its search box has it, and the marked row stays in sight.</summary>
public static class McpToolPicker
{
    public static readonly DependencyProperty FollowsProperty = DependencyProperty.RegisterAttached(
        "Follows", typeof(bool), typeof(McpToolPicker), new PropertyMetadata(false, (d, _) => ((ListBox)d).SelectionChanged += (s, _) =>
        {
            if (((ListBox)s).SelectedItem is { } row)
            {
                ((ListBox)s).ScrollIntoView(row);
            }
        }));

    /// <summary>The box is made only when the list opens, so it takes the keyboard as soon as it is there.</summary>
    public static readonly DependencyProperty TakesKeyboardProperty = DependencyProperty.RegisterAttached(
        "TakesKeyboard", typeof(bool), typeof(McpToolPicker), new PropertyMetadata(false, (d, _) => ((TextBox)d).Loaded += (s, _) => ((TextBox)s).Focus()));

    public static bool GetFollows(DependencyObject d) => (bool)d.GetValue(FollowsProperty);

    public static void SetFollows(DependencyObject d, bool value) => d.SetValue(FollowsProperty, value);

    public static bool GetTakesKeyboard(DependencyObject d) => (bool)d.GetValue(TakesKeyboardProperty);

    public static void SetTakesKeyboard(DependencyObject d, bool value) => d.SetValue(TakesKeyboardProperty, value);
}
