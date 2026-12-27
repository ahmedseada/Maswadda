using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>One line of a <see cref="HookPicker"/>: something to choose, or the heading of a group.</summary>
/// <param name="Choose">Null for a heading.</param>
public sealed record PickRow(string Id, string Text, Func<Task>? Choose)
{
    public bool IsHeading => Choose is null;

    public bool IsChosen { get; init; }

    public bool IsEnabled { get; init; } = true;

    /// <summary>Beside the text: the kind of a card.</summary>
    public string? Detail { get; init; }

    public string? ToolTip { get; init; }

    public bool CanChoose => !IsHeading && IsEnabled;

    public static PickRow Heading(string text) => new($"group.{text}".ToLowerInvariant(), text, null) { IsEnabled = false };
}

/// <summary>A choice of "When…" with short headings and a search by typing. Its rows are made when it opens; the cards of a pad come from the background.</summary>
/// <param name="hint">Shown while nothing is chosen.</param>
/// <param name="rows">What is there at once.</param>
/// <param name="more">What has to be read, or null.</param>
public sealed class HookPickerViewModel(string hint, Func<IReadOnlyList<PickRow>> rows, Func<CancellationToken, Task<IReadOnlyList<PickRow>>>? more, Action<Exception> onError)
    : ObservableObject, IDisposable
{
    private IReadOnlyList<PickRow> _all = [];
    private IReadOnlyList<PickRow> _shown = [];
    private CancellationTokenSource? _reading;
    private string? _text;
    private string _search = string.Empty;
    private bool _isOpen;
    private bool _isLoading;
    private bool _isVisible = true;

    /// <summary>The chosen words, or the hint.</summary>
    public string Text => _text ?? hint;

    public bool IsChosen => _text is not null;

    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsNothingFound));
            }
        }
    }

    public IReadOnlyList<PickRow> Rows
    {
        get => _shown;
        private set
        {
            if (SetProperty(ref _shown, value))
            {
                OnPropertyChanged(nameof(IsNothingFound));
            }
        }
    }

    public bool IsNothingFound => IsOpen && !IsLoading && Rows.Count == 0;

    public string Search
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? string.Empty))
            {
                Rows = Found(_all, _search);
            }
        }
    }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (!SetProperty(ref _isOpen, value))
            {
                return;
            }

            if (value)
            {
                Reading = ReadAsync();
            }
            else
            {
                StopReading();
                _all = [];
                Search = string.Empty;
                Rows = [];
            }
        }
    }

    /// <summary>Reading the rows, for tests.</summary>
    public Task Reading { get; private set; } = Task.CompletedTask;

    public void Show(string? text, bool isVisible = true)
    {
        IsVisible = isVisible;
        if (_text != text)
        {
            _text = text;
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(IsChosen));
        }
    }

    public async Task ChooseAsync(PickRow? row)
    {
        if (row is not { CanChoose: true })
        {
            return;
        }

        IsOpen = false;
        try
        {
            await row.Choose!();
        }
        catch (Exception ex)
        {
            onError(ex);
        }
    }

    public void Dispose() => IsOpen = false;

    /// <summary>The rows with all typed words in their text or heading, under their headings.</summary>
    public static IReadOnlyList<PickRow> Found(IReadOnlyList<PickRow> all, string search)
    {
        ArgumentNullException.ThrowIfNull(all);
        string[] words = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return all;
        }

        List<PickRow> found = [];
        PickRow? heading = null;
        bool isSaid = true;
        foreach (PickRow row in all)
        {
            if (row.IsHeading)
            {
                (heading, isSaid) = (row, false);
                continue;
            }

            if (!words.All(w => Has(row.Text, w) || Has(row.Detail, w) || Has(heading?.Text, w)))
            {
                continue;
            }

            if (!isSaid)
            {
                found.Add(heading!);
                isSaid = true;
            }

            found.Add(row);
        }

        return found;

        static bool Has(string? text, string word) => text?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    private async Task ReadAsync()
    {
        _all = rows();
        Rows = _all;
        if (more is null)
        {
            return;
        }

        StopReading();
        CancellationTokenSource reading = _reading = new();
        IsLoading = true;
        try
        {
            IReadOnlyList<PickRow> read = await Task.Run(() => more(reading.Token), reading.Token);
            if (ReferenceEquals(reading, _reading))
            {
                _all = [.. _all, .. read];
                Rows = Found(_all, Search);
            }
        }
        catch (OperationCanceledException)
        {
            // It was closed.
        }
        catch (Exception ex)
        {
            onError(ex);
        }
        finally
        {
            if (ReferenceEquals(reading, _reading))
            {
                IsLoading = false;
            }
        }
    }

    private void StopReading()
    {
        CancellationTokenSource? reading = _reading;
        _reading = null;
        reading?.Cancel();
        IsLoading = false;
    }
}
