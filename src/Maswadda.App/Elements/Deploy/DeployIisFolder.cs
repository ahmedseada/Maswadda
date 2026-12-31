using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Deploy;

namespace Maswadda.App.Elements;

/// <summary>What the user chose for <see cref="DeployProject.IisFolder"/>.</summary>
public sealed record DeployFolderWish(string? Folder);

/// <summary>
/// The folder that IIS runs an app from, as a value that can be typed or browsed for, in Live's sheet and in the window that asks for the
/// place. The helper alone knows which folders can be used: it is asked a moment after the last key, and its reason stands under the box.
/// </summary>
public sealed class DeployIisFolderBox : ObservableObject
{
    /// <summary>In milliseconds. One question for a word, not one for each letter.</summary>
    private const int Pause = 350;

    private readonly string? _ofCard;
    private readonly Func<string?, Task<DeployFolderAnswer?>> _find;
    private readonly Func<DeployFolderWish, Task>? _save;
    private string? _own;
    private string? _wish;
    private string _text;
    private string? _problem;
    private string? _from;
    private int _looks;

    /// <param name="own">See <see cref="DeployProject.IisFolder"/>.</param>
    /// <param name="ofCard">The app's folder in that of the card; null when the card has none.</param>
    /// <param name="now">What is known before the helper is asked.</param>
    /// <param name="find">Asks the helper; null when it can't say.</param>
    /// <param name="save">Takes what was chosen at once; null in a window, which takes it with everything else.</param>
    public DeployIisFolderBox(string? own, string? ofCard, string? now, Func<string?, Task<DeployFolderAnswer?>> find, Func<string?> browse, Func<DeployFolderWish, Task>? save, Action<Exception> report)
    {
        (_own, _wish, _ofCard, _find, _save) = (own, own, ofCard, find, save);
        _text = Known(own) ?? now ?? string.Empty;
        BrowseCommand = new AsyncRelayCommand(() => browse() is { } folder ? TakeAsync(folder) : Task.CompletedTask, onError: report);
        UsualCommand = new AsyncRelayCommand(() => TakeAsync(string.Empty), onError: report);
        OfCardCommand = new AsyncRelayCommand(() => TakeAsync(null), onError: report);
        CommitCommand = new AsyncRelayCommand(CommitAsync, onError: report);
        UndoCommand = new AsyncRelayCommand(() => TakeAsync(_own), onError: report);
    }

    public ICommand BrowseCommand { get; }

    /// <summary>Back to the folder that Maswadda chooses.</summary>
    public ICommand UsualCommand { get; }

    /// <summary>Back to the folder that the card has for all its apps.</summary>
    public ICommand OfCardCommand { get; }

    /// <summary>What is typed is done.</summary>
    public ICommand CommitCommand { get; }

    /// <summary>Takes back what is typed.</summary>
    public ICommand UndoCommand { get; }

    public string Text
    {
        get => _text;
        set
        {
            if (_text != (value ?? string.Empty))
            {
                (_text, _wish, IsTyping) = (value ?? string.Empty, value?.Trim() ?? string.Empty, true);
                Say(null, null);
                _ = LookAsync(Pause);
            }
        }
    }

    public bool IsTyping { get; private set; }

    /// <summary>Why the folder can't be used, in the words of the helper.</summary>
    public string? Problem => _problem;

    /// <summary>That the next deploy moves it; null when it stays.</summary>
    public string? MoveText => _from is null ? null : $"It moves here from {_from} with the next deploy.";

    public bool CanBeUsual => (_wish ?? _ofCard) is { Length: > 0 };

    public bool CanBeOfCard => _ofCard is not null && _wish is not null;

    /// <summary>Null when the user changed nothing.</summary>
    internal DeployFolderWish? Wish => _wish == _own ? null : new DeployFolderWish(_wish);

    internal bool IsOf(string? own, string? ofCard) => _own == own && _ofCard == ofCard;

    private string? Known(string? wish) => (wish ?? _ofCard) is { Length: > 0 } folder ? folder : null;

    /// <summary>Asks again, for example because the place is another one now.</summary>
    /// <param name="pause">In milliseconds, when more can follow.</param>
    internal async Task LookAsync(int pause = 0)
    {
        int look = ++_looks;
        if (pause > 0)
        {
            await Task.Delay(pause);
        }

        if (look != _looks)
        {
            return;
        }

        DeployFolderAnswer? answer = await _find(_wish ?? _ofCard);
        if (look == _looks)
        {
            if (answer is not null && !IsTyping)
            {
                _text = answer.Folder;
            }

            Say(answer?.Problem, answer?.From);
        }
    }

    private Task TakeAsync(string? wish)
    {
        (_wish, _text) = (wish, Known(wish) ?? _text);
        return CommitAsync();
    }

    /// <summary>A folder that is refused is not taken, and stays in the box with the reason.</summary>
    private async Task CommitAsync()
    {
        IsTyping = false;
        await LookAsync();
        if (_problem is null && _save is not null && Wish is { } wish)
        {
            _own = wish.Folder;
            await _save(wish);
        }
    }

    private void Say(string? problem, string? from)
    {
        (_problem, _from) = (problem, from);
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>The box of a <see cref="DeployIisFolderBox"/>: what is typed counts with Enter or when the box is left, and Escape takes it back.</summary>
public sealed class DeployFolderTextBox : TextBox
{
    public DeployFolderTextBox() => SetResourceReference(StyleProperty, typeof(TextBox)); // otherwise the look of the app is only for TextBox itself

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (DataContext is DeployIisFolderBox { IsTyping: true } box && e.Key is Key.Enter or Key.Escape)
        {
            (e.Key == Key.Enter ? box.CommitCommand : box.UndoCommand).Execute(null);
            e.Handled = true;
        }
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (DataContext is DeployIisFolderBox { IsTyping: true } box)
        {
            box.CommitCommand.Execute(null);
        }
    }
}
