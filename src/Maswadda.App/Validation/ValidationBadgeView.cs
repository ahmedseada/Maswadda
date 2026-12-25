using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.Application.Validation;

namespace Maswadda.App.Validation;

/// <summary>
/// The card header badge: ✔ N passing / ✖ N failing / ⏱ timed out / ⚠ couldn't run / ◌ testing…, with the details
/// in the tooltip. Hidden for cards never validated. Click (or Enter/Space, or UI Automation Invoke) opens the
/// Validation panel on that card's result. Usage in a card template:
/// <c>&lt;validation:ValidationBadgeView ItemId="{Binding Id}"/&gt;</c>.
/// </summary>
/// <remarks>Placed in ElementChrome's header, so every card shows its badge.</remarks>
public sealed class ValidationBadgeView : Button
{
    public static readonly DependencyProperty ItemIdProperty = DependencyProperty.Register(
        nameof(ItemId), typeof(Guid), typeof(ValidationBadgeView), new PropertyMetadata(Guid.Empty, (d, _) => ((ValidationBadgeView)d).Refresh()));

    private static readonly ControlTemplate PlainTemplate = CreateTemplate();

    private readonly Border _pill;
    private readonly TextBlock _text;
    private ValidationBadgeStore? _store;

    public ValidationBadgeView()
    {
        _text = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _pill = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 1, 7, 2),
            BorderThickness = new Thickness(1),
            Child = _text,
            Background = Brushes.Transparent
        };
        Template = PlainTemplate;
        Content = _pill;
        Cursor = Cursors.Hand;
        Focusable = true;
        Visibility = Visibility.Collapsed;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(4, 0, 0, 0);
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    public Guid ItemId
    {
        get => (Guid)GetValue(ItemIdProperty);
        set => SetValue(ItemIdProperty, value);
    }

    protected override void OnClick()
    {
        base.OnClick();
        ValidationCommands.ShowResult.Execute(ItemId, this);
    }

    private static ControlTemplate CreateTemplate()
    {
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = presenter };

        // Sealed, it belongs to no thread; otherwise to the first that shows a badge.
        template.Seal();
        return template;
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
        AutomationProperties.SetAutomationId(this, $"ValidationBadge_{ItemId:N}");
        ValidationBadge? badge = ItemId == Guid.Empty ? null : ValidationBadgeStore.Current?.BadgeFor(ItemId);
        if (badge is null)
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        string brushKey = ValidationToneToBrushConverter.KeyFor(badge.Tone);
        _text.Text = $"{badge.Glyph} {badge.Text}";
        _text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        _pill.SetResourceReference(Border.BorderBrushProperty, brushKey);
        ToolTip = badge.ToolTip;
        AutomationProperties.SetName(this, $"Tests: {badge.Text}");
        Visibility = Visibility.Visible;
    }
}
