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

    /// <summary>
    /// The most pictures in one text. Every picture is laid out as a control, so in a very long text the emoji after these stay in
    /// one colour; without the limit such a text would hold up the app.
    /// </summary>
    internal const int MostPictures = 200;

    // A box lays out its whole text a second time to show it in colour, so a longer one stays in one colour.
    private const int LongestBox = 5_000;

    // What a hidden text shows when it comes into sight.
    private static readonly DependencyProperty LaterProperty = DependencyProperty.RegisterAttached(
        "Later", typeof(Action), typeof(EmojiText), new PropertyMetadata(null));

    // The text while it is shown with pictures.
    private static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
        "Shown", typeof(string), typeof(EmojiText), new PropertyMetadata(null));

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    /// <summary>Whether a text box shows this text in colour while the keyboard is elsewhere.</summary>
    internal static bool IsInColour(string text) => text.Length <= LongestBox && EmojiRules.HasEmoji(text);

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
        if (IsLater(block, text, () => Show(block, text)))
        {
            return;
        }

        IReadOnlyList<EmojiPiece>? pieces = EmojiRules.Split(text, MostPictures);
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

        block.Inlines.Add(ToSpan(pieces)); // filled before, or each piece would change the whole text
    }

    /// <summary>
    /// True for a text with emoji that is out of sight: <paramref name="show"/> then runs when it comes into sight. The text
    /// under an open editor changes with every key, and would be made again each time for nobody.
    /// </summary>
    internal static bool IsLater(TextBlock block, string? text, Action show)
    {
        bool waits = block.GetValue(LaterProperty) is not null;
        bool isLater = !block.IsVisible && EmojiRules.HasEmoji(text) && PresentationSource.FromVisual(block) is not null;
        if (isLater)
        {
            block.SetValue(LaterProperty, show);
        }
        else if (waits)
        {
            block.ClearValue(LaterProperty);
        }

        if (isLater != waits)
        {
            block.IsVisibleChanged -= OnVisibleChanged;
            if (isLater)
            {
                block.IsVisibleChanged += OnVisibleChanged;
            }
        }

        return isLater;
    }

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
        {
            ((Action?)((TextBlock)sender).GetValue(LaterProperty))?.Invoke();
        }
    }

    /// <summary>The text as one inline: a Run, or a Span when there is emoji in it.</summary>
    public static Inline ToInline(string text)
    {
        return EmojiRules.Split(text, MostPictures) is { } pieces ? ToSpan(pieces) : new Run(text);
    }

    private static Span ToSpan(IReadOnlyList<EmojiPiece> pieces)
    {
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
