using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ViewModels;
using Path = System.Windows.Shapes.Path;

namespace Maswadda.App.Elements;

/// <summary>
/// Actions of app features on one list row (<see cref="IListRowActionProvider"/>). <c>ListRowActions.IsEnabled="True"</c>
/// on the row's TextBox gives it a context menu (the usual editing commands, the row's actions, the card's own menu) and
/// a small button per action with an icon, inside its end edge next to the microphone and shown by the same rules. On the
/// row's container it gives the rest of the row (check box, grip) the row's actions and the card's menu.
/// </summary>
public static class ListRowActions
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(ListRowActions),
        new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty AdornerProperty = DependencyProperty.RegisterAttached(
        "Adorner",
        typeof(RowActionAdorner),
        typeof(ListRowActions),
        new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>The actions features offer on <paramref name="row"/>; none for a card that is not on a board.</summary>
    public static IReadOnlyList<ActionDescriptor> For(CanvasItemViewModel? list, object? row)
    {
        if (list?.Host is not { } host || row is null)
        {
            return [];
        }

        return list is StructuredListElementViewModel card && row is ListRowViewModel at
            ? [.. host.CreateActionContext().Board.ListRowActionProviders.SelectMany(p => p.GetRowActions(card, at))]
            : (list as IRowKeys)?.RowActions(row) ?? [];
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not true)
        {
            return;
        }

        var menu = new ContextMenu();
        menu.Opened += (_, _) => BuildMenu(menu, element);
        element.ContextMenu = menu;
        if (element is TextBox box)
        {
            box.Loaded += (_, _) => Attach(box);
            box.Unloaded += (_, _) => Detach(box);
        }
    }

    /// <summary>Fills the row's menu for its state now.</summary>
    public static void BuildMenu(ContextMenu menu, FrameworkElement element)
    {
        menu.Items.Clear();
        CanvasItemViewModel? card = ElementChrome.GetOwner(element);
        IReadOnlyList<ActionDescriptor> rowActions = For(card, element.DataContext);
        IReadOnlyList<ActionDescriptor> CardMenu() => card?.Host is { } host
            ? CardActionLayout.GroupForContextMenu(card.GetActions(host.CreateActionContext(), ActionPlacement.ContextMenu))
            : [];

        if (element is TextBox)
        {
            foreach (RoutedUICommand command in new[] { ApplicationCommands.Cut, ApplicationCommands.Copy, ApplicationCommands.Paste, ApplicationCommands.SelectAll })
            {
                menu.Items.Add(new MenuItem { Command = command, CommandTarget = element });
            }
        }
        else if (rowActions.Count == 0)
        {
            ActionMenuBuilder.Populate(menu, CardMenu());
            return;
        }

        if (rowActions.Count > 0)
        {
            AddSection(menu, rowActions, element);
        }

        if (card?.Host is not null)
        {
            AddSection(menu, [new ActionDescriptor("row.card", "Card") { ToolTip = "The menu of the whole card", LazyChildren = CardMenu }], element);
        }
    }

    private static void AddSection(ContextMenu menu, IReadOnlyList<ActionDescriptor> actions, FrameworkElement scope)
    {
        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        foreach (object entry in ActionMenuBuilder.BuildItems(actions, scope))
        {
            menu.Items.Add(entry);
        }
    }

    private static void Attach(TextBox box)
    {
        if (ElementChrome.GetOwner(box) is not StructuredListElementViewModel || // the actions of the other cards have no icon
            box.GetValue(AdornerProperty) is RowActionAdorner || AdornerLayer.GetAdornerLayer(box) is not { } layer)
        {
            return;
        }

        var adorner = new RowActionAdorner(box);
        layer.Add(adorner);
        box.SetValue(AdornerProperty, adorner);
    }

    private static void Detach(TextBox box)
    {
        if (box.GetValue(AdornerProperty) is not RowActionAdorner adorner)
        {
            return;
        }

        adorner.Release();
        AdornerLayer.GetAdornerLayer(box)?.Remove(adorner);
        box.ClearValue(AdornerProperty);
    }

    /// <summary>The button of the row's first action with an icon, drawn beside the microphone (see VoiceDictation).</summary>
    private sealed class RowActionAdorner : Adorner
    {
        private const double Size = 22;

        private readonly TextBox _box;
        private readonly Button _button;
        private readonly Path _icon;
        private readonly VisualCollection _visuals;

        public RowActionAdorner(TextBox box)
            : base(box)
        {
            _box = box;
            _icon = new Path { Width = 13, Height = 13, Stretch = Stretch.Uniform, StrokeThickness = 1.6 };
            _icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextSecondaryBrush");
            _button = new Button { Content = _icon, Width = Size, Height = Size, Focusable = false, IsTabStop = false, Cursor = Cursors.Hand };
            if (box.TryFindResource("VoiceMicButtonStyle") is Style style)
            {
                _button.Style = style;
            }

            _button.Click += OnClick;
            _visuals = new VisualCollection(this) { _button };

            // Room for the button so it never covers text.
            box.Padding = new Thickness(box.Padding.Left, box.Padding.Top, box.Padding.Right + Size, box.Padding.Bottom);

            box.IsKeyboardFocusWithinChanged += OnStateChanged;
            box.IsVisibleChanged += OnStateChanged;
            box.MouseEnter += OnStateChanged;
            box.MouseLeave += OnStateChanged;
            box.TextChanged += OnStateChanged;
            MouseEnter += OnStateChanged;
            MouseLeave += OnStateChanged;
            Refresh();
        }

        protected override int VisualChildrenCount => _visuals.Count;

        public void Release()
        {
            _box.IsKeyboardFocusWithinChanged -= OnStateChanged;
            _box.IsVisibleChanged -= OnStateChanged;
            _box.MouseEnter -= OnStateChanged;
            _box.MouseLeave -= OnStateChanged;
            _box.TextChanged -= OnStateChanged;
            _box.Padding = new Thickness(_box.Padding.Left, _box.Padding.Top, Math.Max(0, _box.Padding.Right - Size), _box.Padding.Bottom);
        }

        protected override Visual GetVisualChild(int index) => _visuals[index];

        protected override Size MeasureOverride(Size constraint)
        {
            _button.Measure(new Size(Size, Size));
            return base.MeasureOverride(constraint);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double height = _box.ActualHeight;
            double top = height <= 34 ? Math.Max(0, (height - Size) / 2) : 4; // as the microphone
            double fromEnd = VoiceDictation.GetShowMic(_box) ? Size * 2 : Size;
            _button.Arrange(new Rect(Math.Max(0, _box.ActualWidth - fromEnd - 3), top, Size, Size));
            return finalSize;
        }

        private ActionDescriptor? Current() =>
            For(ElementChrome.GetOwner(_box), _box.DataContext).FirstOrDefault(a => a.IconKey is not null);

        private void OnStateChanged(object sender, RoutedEventArgs e) => Refresh();

        private void OnStateChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();

        private void Refresh()
        {
            ActionDescriptor? action = _box.IsVisible && (_box.IsKeyboardFocusWithin || _box.IsMouseOver || IsMouseOver) ? Current() : null;
            _button.Visibility = action is null ? Visibility.Hidden : Visibility.Visible;
            if (action is not null)
            {
                _icon.Data = _box.TryFindResource(action.IconKey!) as Geometry;
                _button.ToolTip = action.ToolTip ?? action.Label;
                AutomationProperties.SetName(_button, action.Label);
            }

            InvalidateArrange();
        }

        private void OnClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            Current()?.TryExecute();
        }
    }
}
