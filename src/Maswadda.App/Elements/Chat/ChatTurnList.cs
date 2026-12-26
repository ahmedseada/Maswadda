using System.Windows;
using System.Windows.Controls;

namespace Maswadda.App.Elements;

/// <summary>
/// The conversation of a chat, on the card and in the panel. Its DataContext has the commands of the answers: CopyCommand, AddCardCommand
/// and RetryCommand. Its look is ChatTurnListStyle.
/// </summary>
public sealed class ChatTurnList : ItemsControl
{
    public static readonly DependencyProperty StartProperty = DependencyProperty.Register(
        nameof(Start), typeof(ChatStart), typeof(ChatTurnList), new PropertyMetadata(null));

    public static readonly DependencyProperty NoteProperty = DependencyProperty.Register(
        nameof(Note), typeof(string), typeof(ChatTurnList), new PropertyMetadata(null));

    /// <summary>What an empty chat shows, else null.</summary>
    public ChatStart? Start
    {
        get => (ChatStart?)GetValue(StartProperty);
        set => SetValue(StartProperty, value);
    }

    /// <summary>A line after the last answer, or null.</summary>
    public string? Note
    {
        get => (string?)GetValue(NoteProperty);
        set => SetValue(NoteProperty, value);
    }
}
