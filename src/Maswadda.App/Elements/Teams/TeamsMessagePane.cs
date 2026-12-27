using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Maswadda.App.Emoji;
using Maswadda.Application.Teams;

namespace Maswadda.App.Elements;

/// <summary>
/// The scrolling part of a Teams Chat card. It stays at the newest message unless the user scrolled up, keeps its place when older
/// ones come above, and tells the card when the user looks at it: the pad was opened, or the window came back.
/// </summary>
public sealed class TeamsMessagePane : ScrollViewer
{
    private const double Near = 24;

    private Window? _window;
    private bool _isAtEnd = true;

    public TeamsMessagePane()
    {
        Focusable = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ScrollChanged += OnScrolled;
    }

    private TeamsChatElementViewModel? Card => DataContext as TeamsChatElementViewModel;

    private bool IsOnScreen =>
        IsVisible && PresentationSource.FromVisual(this)?.RootVisual is FrameworkElement root
        && TransformToAncestor(root).TransformBounds(new Rect(RenderSize)).IntersectsWith(new Rect(root.RenderSize));

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isAtEnd = true;
        ScrollToEnd();
        Card?.Look(isShown: true);
        if (_window is null && Window.GetWindow(this) is { } window)
        {
            _window = window;
            window.Activated += OnActivated;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Card?.Look(isShown: false);
        if (_window is { } window)
        {
            window.Activated -= OnActivated;
            _window = null;
        }
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (IsOnScreen)
        {
            Card?.Look(isShown: true);
        }
    }

    private void OnScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != this)
        {
            return;
        }

        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            if (_isAtEnd)
            {
                ScrollToEnd();
            }
            else if (e.ExtentHeightChange > 0 && Card is { IsAddingOlder: true } card)
            {
                card.IsAddingOlder = false;
                ScrollToVerticalOffset(e.VerticalOffset + e.ExtentHeightChange);
            }

            return;
        }

        _isAtEnd = e.VerticalOffset >= ScrollableHeight - Near;
        if (e.VerticalChange < 0 && e.VerticalOffset < Near)
        {
            Card?.ReadOlder();
        }
    }
}

/// <summary>The box for a message: Enter sends it, Shift+Enter makes a new line. Writing in it counts as looking at the chat.</summary>
public sealed class TeamsMessageBox : TextBox
{
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && DataContext is TeamsChatElementViewModel card)
        {
            e.Handled = true;
            if (!e.IsRepeat)
            {
                card.SendCommand.Execute(null);
            }
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        (DataContext as TeamsChatElementViewModel)?.Look(isShown: true);
    }
}

/// <summary>Puts the parts of a message into a text block: text with its emoji, and links that open only on a click.</summary>
public static class TeamsMessageText
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.RegisterAttached(
        "Row", typeof(TeamsMessageRow), typeof(TeamsMessageText), new PropertyMetadata(null));

    public static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached(
        "Parts", typeof(IReadOnlyList<TeamsPart>), typeof(TeamsMessageText), new PropertyMetadata(null, OnPartsChanged));

    public static TeamsMessageRow? GetRow(DependencyObject element) => (TeamsMessageRow?)element.GetValue(RowProperty);

    public static void SetRow(DependencyObject element, TeamsMessageRow? value) => element.SetValue(RowProperty, value);

    public static IReadOnlyList<TeamsPart>? GetParts(DependencyObject element) => (IReadOnlyList<TeamsPart>?)element.GetValue(PartsProperty);

    public static void SetParts(DependencyObject element, IReadOnlyList<TeamsPart>? value) => element.SetValue(PartsProperty, value);

    private static void OnPartsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block)
        {
            return;
        }

        var all = new Span(); // filled before it is shown, so that the text is laid out once
        foreach (TeamsPart part in (IReadOnlyList<TeamsPart>?)e.NewValue ?? [])
        {
            all.Inlines.Add(part.Address is null && !part.OpensTeams ? EmojiText.ToInline(part.Text) : Link(block, part));
        }

        block.Inlines.Clear();
        block.Inlines.Add(all);
    }

    private static Hyperlink Link(TextBlock block, TeamsPart part)
    {
        var link = new Hyperlink(EmojiText.ToInline(part.Text)) { ToolTip = part.Address ?? "Open in Teams", Focusable = true };
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        AutomationProperties.SetName(link, part.Text);
        link.Click += (_, _) => (ElementChrome.GetOwner(block) as TeamsChatElementViewModel)?.Open(part, GetRow(block));
        return link;
    }
}
