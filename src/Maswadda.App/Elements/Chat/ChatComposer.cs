using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>Where a message is written, on the card and in the panel: the chosen cards, the text, and Send or Stop. Its look is ChatComposerStyle.</summary>
public sealed class ChatComposer : Control
{
    public static readonly DependencyProperty MessageProperty = Register<ChatMessageBox>(nameof(Message));

    public static readonly DependencyProperty PlaceholderProperty = Register<string>(nameof(Placeholder));

    public static readonly DependencyProperty StopCommandProperty = Register<ICommand>(nameof(StopCommand));

    public static readonly DependencyProperty ShowsStopProperty = Register<bool>(nameof(ShowsStop));

    public static readonly DependencyProperty CardsProperty = Register<object>(nameof(Cards));

    public static readonly DependencyProperty ChoicesProperty = Register<object>(nameof(Choices));

    public ChatMessageBox? Message
    {
        get => (ChatMessageBox?)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public string? Placeholder
    {
        get => (string?)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public ICommand? StopCommand
    {
        get => (ICommand?)GetValue(StopCommandProperty);
        set => SetValue(StopCommandProperty, value);
    }

    /// <summary>The round button stops the answer instead of sending.</summary>
    public bool ShowsStop
    {
        get => (bool)GetValue(ShowsStopProperty);
        set => SetValue(ShowsStopProperty, value);
    }

    /// <summary>The chosen cards, over the text.</summary>
    public object? Cards
    {
        get => GetValue(CardsProperty);
        set => SetValue(CardsProperty, value);
    }

    /// <summary>What can be switched, beside the round button.</summary>
    public object? Choices
    {
        get => GetValue(ChoicesProperty);
        set => SetValue(ChoicesProperty, value);
    }

    /// <summary>A click beside the text goes on writing it.</summary>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!e.Handled && GetTemplateChild("PART_Input") is ChatInputBox input)
        {
            e.Handled = input.Focus();
        }
    }

    private static DependencyProperty Register<T>(string name) =>
        DependencyProperty.Register(name, typeof(T), typeof(ChatComposer), new PropertyMetadata(default(T)));
}
