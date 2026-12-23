using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Maswadda.Application.Validation;
using ValidationResult = Maswadda.Application.Validation.ValidationResult;

namespace Maswadda.App.Validation;

/// <summary>
/// Rich body of a linked "Test results" card: headline, then each failure with a clickable file:line that opens in
/// VS Code or the default editor. Shown only on result cards (cards created by a validation run); everywhere else it
/// collapses, and the card's own Markdown text stays the readable fallback.
/// Usage in a card body: <c>&lt;validation:ValidationResultCardView ItemId="{Binding Id}" IsSuppressed="{Binding IsEditing}"/&gt;</c>.
/// </summary>
/// <remarks>Part of the Code element's body template (Elements/Code/CodeElement.xaml); result cards are Code cards (language markdown).</remarks>
public sealed class ValidationResultCardView : ContentControl
{
    public static readonly DependencyProperty ItemIdProperty = DependencyProperty.Register(
        nameof(ItemId), typeof(Guid), typeof(ValidationResultCardView), new PropertyMetadata(Guid.Empty, (d, _) => ((ValidationResultCardView)d).Refresh()));

    public static readonly DependencyProperty IsSuppressedProperty = DependencyProperty.Register(
        nameof(IsSuppressed), typeof(bool), typeof(ValidationResultCardView), new PropertyMetadata(false, (d, _) => ((ValidationResultCardView)d).Refresh()));

    private ValidationBadgeStore? _store;

    public ValidationResultCardView()
    {
        Visibility = Visibility.Collapsed;
        Focusable = false;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    public Guid ItemId
    {
        get => (Guid)GetValue(ItemIdProperty);
        set => SetValue(ItemIdProperty, value);
    }

    /// <summary>True while the card is edited: the raw Markdown shows instead.</summary>
    public bool IsSuppressed
    {
        get => (bool)GetValue(IsSuppressedProperty);
        set => SetValue(IsSuppressedProperty, value);
    }

    private void Attach()
    {
        Detach();
        _store = ValidationBadgeStore.Current;
        if (_store is not null)
        {
            _store.Changed += OnStoreChanged;
        }

        Refresh();
    }

    private void Detach()
    {
        if (_store is not null)
        {
            _store.Changed -= OnStoreChanged;
            _store = null;
        }
    }

    private void OnStoreChanged(Guid itemId)
    {
        if (itemId == ItemId)
        {
            Refresh();
        }
    }

    private void Refresh()
    {
        StoredValidationResult? stored = ItemId == Guid.Empty ? null : ValidationBadgeStore.Current?.GetByResultCard(ItemId);
        if (stored is null || IsSuppressed)
        {
            Visibility = Visibility.Collapsed;
            Content = null;
            return;
        }

        ValidationResult result = stored.Result;
        ValidationBadge badge = ValidationBadge.From(result);
        var panel = new StackPanel();

        var headline = new TextBlock
        {
            Text = ValidationReportFormatter.Headline(result),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        headline.SetResourceReference(TextBlock.ForegroundProperty, ValidationToneToBrushConverter.KeyFor(badge.Tone));
        panel.Children.Add(headline);

        var context = new TextBlock
        {
            Text = $"{result.Command} · {ValidationBadge.FormatDuration(result.Duration)} · {result.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm}",
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 6)
        };
        context.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        panel.Children.Add(context);

        foreach (TestFailure failure in result.Failures.Take(100))
        {
            panel.Children.Add(FailureRow(failure, result.Target));
        }

        var details = new TextBlock { Margin = new Thickness(0, 4, 0, 0), FontSize = 11 };
        var link = new Hyperlink(new Run("Open in the Validation panel / re-run")) { ToolTip = "Show the full output and run again" };
        link.Click += (_, e) =>
        {
            e.Handled = true;
            ValidationCommands.ShowResult.Execute(stored.ItemId, this);
        };
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        details.Inlines.Add(link);
        panel.Children.Add(details);

        var surface = new Border { Child = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        surface.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        Content = surface;
        Visibility = Visibility.Visible;
    }

    private FrameworkElement FailureRow(TestFailure failure, string target)
    {
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var name = new TextBlock { Text = "✖ " + failure.Name, FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = failure.Name };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        row.Children.Add(name);

        var message = new TextBlock { Text = failure.Message, FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxHeight = 32, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = failure.Details ?? failure.Message };
        message.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        row.Children.Add(message);

        if (ValidationReportFormatter.Location(failure, target) is { } where)
        {
            var locationText = new TextBlock { FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Consolas") };
            if (failure.FilePath is not null)
            {
                var open = new Hyperlink(new Run(where)) { ToolTip = $"Open {failure.FilePath}" + (failure.Line is { } l ? $" at line {l}" : string.Empty), Cursor = Cursors.Hand };
                open.Click += (_, e) =>
                {
                    e.Handled = true;
                    ValidationCommands.OpenFailure.Execute(failure, this);
                };
                open.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
                locationText.Inlines.Add(open);
            }
            else
            {
                locationText.Text = where + " of the Code card";
                locationText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            }

            row.Children.Add(locationText);
        }

        return row;
    }
}
