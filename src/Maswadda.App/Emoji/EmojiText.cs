using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Maswadda.App.Emoji;

/// <summary>
/// Shows text with its emoji in colour. Set <c>EmojiText.Text</c> in place of <c>TextBlock.Text</c>, or on a Span in place of
/// a Run's Text. Only what is drawn changes: the text itself, and so copying, searching and saving, stays as it is.
/// Cards use it through <c>VariableView.Text</c>.
/// </summary>
public static class EmojiText
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(EmojiText), new PropertyMetadata(null, OnTextChanged));

    // The text while it is shown with pictures.
    private static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(string), typeof(EmojiText), new PropertyMetadata(null));

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        switch (d)
        {
            case TextBlock block:
                Show(block, (string?)e.NewValue);
                break;
            case Span span:
                span.Inlines.Clear();
                span.Inlines.Add(ToInline((string?)e.NewValue ?? string.Empty));
                break;
        }
    }

    /// <summary>Puts <paramref name="text"/> into <paramref name="block"/>; without emoji this is its Text and nothing else.</summary>
    public static void Show(TextBlock block, string? text)
    {
        IReadOnlyList<EmojiPiece>? pieces = EmojiRules.Split(text);
        if (block.GetValue(ShownProperty) is string shown)
        {
            block.Inlines.Clear();
            block.ClearValue(ShownProperty);
            if (AutomationProperties.GetName(block) == shown)
            {
                block.ClearValue(AutomationProperties.NameProperty);
            }
        }

        if (pieces is null)
        {
            block.Text = text ?? string.Empty;
            return;
        }

        // Text does not follow the inlines, so it is emptied first; a later plain text is then always a change.
        block.Text = string.Empty;
        block.Inlines.Clear();
        block.SetValue(ShownProperty, text);
        if (block.ReadLocalValue(AutomationProperties.NameProperty) == DependencyProperty.UnsetValue)
        {
            AutomationProperties.SetName(block, text); // a screen reader cannot read the pictures
        }

        foreach (EmojiPiece piece in pieces)
        {
            block.Inlines.Add(ToInline(piece));
        }
    }

    /// <summary>The text as one inline: a Run, or a Span when there is emoji in it.</summary>
    public static Inline ToInline(string text)
    {
        if (EmojiRules.Split(text) is not { } pieces)
        {
            return new Run(text);
        }

        var span = new Span();
        foreach (EmojiPiece piece in pieces)
        {
            span.Inlines.Add(ToInline(piece));
        }

        return span;
    }

    private static Inline ToInline(EmojiPiece piece) =>
        piece.IsEmoji ? new InlineUIContainer(new EmojiPicture(piece.Text)) : new Run(piece.Text);
}
