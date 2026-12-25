using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;

namespace Maswadda.App.Elements;

/// <summary>A place to type a secret. A saved value is never shown again, only replaced.</summary>
public sealed class ApiSecretViewModel(string key, bool isSaved) : ObservableObject
{
    private string _input = string.Empty;
    private bool _isSaved = isSaved;

    /// <summary>Its key in <see cref="IApiSecretStore"/>.</summary>
    public string Key { get; } = key;

    /// <summary>What the user is typing; it is emptied as soon as it is saved.</summary>
    public string Input
    {
        get => _input;
        set
        {
            if (SetProperty(ref _input, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Hint));
            }
        }
    }

    public bool IsSaved
    {
        get => _isSaved;
        set
        {
            if (SetProperty(ref _isSaved, value))
            {
                OnPropertyChanged(nameof(Hint));
            }
        }
    }

    /// <summary>Shown over the empty box.</summary>
    public string Hint => Input.Length > 0 ? string.Empty : IsSaved ? "•••••• saved" : "secret value";
}

/// <summary>A header, query value or form field while it is edited. Its name decides whether it is secret.</summary>
public sealed class ApiRowViewModel : ObservableObject
{
    private bool _isOn;
    private string _name;
    private string _value;

    public ApiRowViewModel(ApiRow row, bool isSaved)
    {
        ArgumentNullException.ThrowIfNull(row);
        Id = row.Id;
        _isOn = row.On;
        _name = row.Name;
        _value = row.Value;
        Secret = new ApiSecretViewModel(ApiRequestRules.RowKey(row.Id), isSaved);
    }

    public string Id { get; }

    public ApiSecretViewModel Secret { get; }

    public bool IsOn
    {
        get => _isOn;
        set => SetProperty(ref _isOn, value);
    }

    public string Name
    {
        get => _name;
        set
        {
            bool wasSecret = IsSecret;
            if (SetProperty(ref _name, value ?? string.Empty) && IsSecret != wasSecret)
            {
                // A half-typed value moves to the hidden box, and back.
                (Value, Secret.Input) = IsSecret ? (string.Empty, Value) : (Secret.Input, string.Empty);
                OnPropertyChanged(nameof(IsSecret));
                OnPropertyChanged(nameof(IsPlain));
            }
        }
    }

    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value ?? string.Empty);
    }

    public bool IsSecret => ApiRequestRules.IsSecretName(Name);

    public bool IsPlain => !IsSecret;

    public ApiRow ToRow() => new() { Id = Id, Name = Name, Value = IsSecret ? string.Empty : Value, On = IsOn, Secret = IsSecret };
}

/// <summary>A list of rows with the label of its add button.</summary>
public sealed record ApiRowList(string AddLabel, ObservableCollection<ApiRowViewModel> Rows);

/// <summary>One part of the form, chosen with a button above it.</summary>
public sealed class ApiSectionViewModel(string label, Action<ApiSectionViewModel> selected) : ObservableObject
{
    private bool _isSelected;

    public string Label { get; } = label;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value)
            {
                selected(this);
            }
        }
    }
}

/// <summary>The answer as the card shows it.</summary>
public sealed class ApiAnswerViewModel
{
    /// <summary>A text box gets slow with more.</summary>
    public const int MaxShown = 100_000;

    public ApiAnswerViewModel(ApiAnswer answer)
    {
        Answer = answer ?? throw new ArgumentNullException(nameof(answer));
        Status = $"{answer.Status} {answer.Reason}".Trim();
        string size = answer.Size is { } bytes ? SizeText(bytes) : "size not given";
        Details = string.Join(" · ", new[] { $"{answer.Milliseconds} ms", size, answer.MediaType }.Where(t => t.Length > 0));
        Headers = string.Join('\n', answer.Headers.Select(h => $"{h.Name}: {h.Value}"));
        string body = answer.Body ?? string.Empty;
        Body = Shorten(body);
        BodyNote = answer.Body is null ? $"Not text ({(answer.MediaType.Length == 0 ? "no type given" : answer.MediaType)}, {size}), so it is not shown."
            : body.Length == 0 ? "The answer has no body."
            : answer.IsCut ? "The answer is too long. Only its start is here."
            : body.Length > MaxShown ? "Only the start is shown. Copy has all of it."
            : string.Empty;
    }

    public ApiAnswer Answer { get; }

    public string Status { get; }

    public bool IsGood => Answer.Status < 400;

    public string Details { get; }

    public string Note => Answer.Note;

    public bool HasNote => Note.Length > 0;

    public string Headers { get; }

    public string Body { get; }

    public bool HasBody => Body.Length > 0;

    public string BodyNote { get; }

    public bool HasBodyNote => BodyNote.Length > 0;

    public static string Shorten(string text) =>
        text.Length <= MaxShown ? text : text[..(char.IsHighSurrogate(text[MaxShown - 1]) ? MaxShown - 1 : MaxShown)];

    private static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB"
    };
}

/// <summary>Lets a <see cref="PasswordBox"/> be bound, which WPF leaves out. The text goes only to <see cref="ApiSecretViewModel.Input"/>.</summary>
public static class ApiSecretBox
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(ApiSecretBox), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);

    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        box.PasswordChanged -= OnPasswordChanged;
        string text = e.NewValue as string ?? string.Empty;
        if (box.Password != text)
        {
            box.Password = text;
        }

        box.PasswordChanged += OnPasswordChanged;
    }

    // SetCurrentValue keeps the binding.
    private static void OnPasswordChanged(object sender, RoutedEventArgs e) => ((PasswordBox)sender).SetCurrentValue(TextProperty, ((PasswordBox)sender).Password);
}
