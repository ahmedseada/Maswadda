using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Sharing;

/// <summary>
/// Follows in which card of a canvas the user types, so that the card is kept for them. The hold ends when they leave the
/// card or stop typing for a while; what is typed until then is saved, and the next key takes the card again.
/// </summary>
public sealed class CardTyping
{
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan Renewal = TimeSpan.FromSeconds(10);

    private readonly UIElement _canvas;
    private readonly Func<Guid?, bool> _hold;
    private readonly Action _leave;
    private readonly DispatcherTimer _timer;
    private CanvasItemViewModel? _card;
    private TextBoxBase? _box;
    private bool _isPaused;
    private long _lastKey;
    private long _lastHold;

    /// <param name="canvas">The canvas with the cards.</param>
    /// <param name="hold">Keeps a card, or with null none; false when somebody else has it.</param>
    /// <param name="leave">Takes the keyboard out of the card.</param>
    public CardTyping(UIElement canvas, Func<Guid?, bool> hold, Action leave)
    {
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        _hold = hold ?? throw new ArgumentNullException(nameof(hold));
        _leave = leave ?? throw new ArgumentNullException(nameof(leave));
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, async (_, _) => await TickAsync(), canvas.Dispatcher) { IsEnabled = false };
        canvas.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => OnFocus(e.NewFocus)), handledEventsToo: true);
        canvas.AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => OnFocus(e.NewFocus)), handledEventsToo: true);
        canvas.PreviewKeyDown += OnKey;
        canvas.PreviewTextInput += (_, e) => OnKey(canvas, e);
    }

    public Guid? Card => _card?.Id;

    /// <summary>Whether anybody else sees the pad now. Otherwise nothing is saved before the user leaves the card, as always.</summary>
    public Func<bool> IsShared { get; init; } = () => true;

    /// <summary>Ends the typing; what is in the editor is saved the way it always is when an editor loses the keyboard.</summary>
    public void Leave()
    {
        if (_card is not null)
        {
            _leave();
        }
    }

    private void OnFocus(IInputElement? now)
    {
        // Another program has the keyboard: the editor is still open, and its caret comes back.
        if (now is null)
        {
            return;
        }

        var box = now as TextBoxBase;
        CanvasItemViewModel? card = box is { IsReadOnly: false } && _canvas.IsAncestorOf(box) ? ElementChrome.GetOwner(box) : null;
        _box = card is null ? null : box;
        if (card == _card)
        {
            return;
        }

        _card = card;
        _isPaused = false;
        _lastKey = Environment.TickCount64;
        _timer.IsEnabled = card is not null;

        // After the card that was left has saved its text: the hold must not end before that.
        _canvas.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_card == card)
            {
                Hold();
            }
        });
    }

    private bool Hold()
    {
        _lastHold = Environment.TickCount64;
        if (_hold(_card?.Id))
        {
            _isPaused = false;
            return true;
        }

        Leave();
        return false;
    }

    private void OnKey(object sender, RoutedEventArgs e)
    {
        if (_card is null)
        {
            return;
        }

        _lastKey = Environment.TickCount64;
        if ((_isPaused || Since(_lastHold) > Renewal) && !Hold())
        {
            e.Handled = true;
        }
    }

    private async Task TickAsync()
    {
        if (_card is null || _isPaused || !IsShared())
        {
            return;
        }

        if (Since(_lastKey) > Silence)
        {
            await PauseAsync();
        }
        else if (Since(_lastHold) > Renewal)
        {
            Hold();
        }
    }

    /// <summary>The user stopped typing but is still in the card: the others see the text and may change the card.</summary>
    public async Task PauseAsync()
    {
        if (_card is not { } card)
        {
            return;
        }

        _isPaused = true;
        (_box as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        await card.SaveWhileEditingAsync();
        await _canvas.Dispatcher.InvokeAsync(() =>
        {
            if (_isPaused && _card == card)
            {
                _hold(null);
            }
        }, DispatcherPriority.Background);
    }

    private static TimeSpan Since(long ticks) => TimeSpan.FromMilliseconds(Environment.TickCount64 - ticks);
}
