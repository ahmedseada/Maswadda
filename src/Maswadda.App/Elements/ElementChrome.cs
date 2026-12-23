using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Elements;

/// <summary>
/// The only control that draws card chrome: outer border and colours, a selection ring that coexists with a
/// custom border, the header (task check, badge, title with inline rename, header extras, direction, linked badge,
/// fold), the body (the element's own DataTemplate, picked by view-model type), the folded state and the eight
/// resize handles on the real edges. Its DataContext is the element view model.
/// </summary>
/// <remarks>
/// Hosts handle canvas-specific behaviour through routed events: drag (mouse events on the chrome) and resize
/// (<see cref="Thumb.DragDeltaEvent"/> bubbling from the handles, whose <c>Tag</c> is N, S, E, W, NE, NW, SE or SW).
/// </remarks>
public class ElementChrome : Control
{
    /// <summary>The chrome's ResourceDictionary (shared element styles + this control's template).</summary>
    public const string ResourceDictionaryPath = "Elements/ElementChrome.xaml";

    /// <summary>
    /// Inherited attached property: the element view model that owns this part of the tree. Set by the chrome and by
    /// preview hosts; shared styles bind to <c>(elements:ElementChrome.Owner).X</c> so they work in row templates too.
    /// </summary>
    public static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
        "Owner",
        typeof(CanvasItemViewModel),
        typeof(ElementChrome),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>Inherited attached property: true inside the popup/maximized preview (bodies may adapt, handles hide).</summary>
    public static readonly DependencyProperty IsPreviewProperty = DependencyProperty.RegisterAttached(
        "IsPreview",
        typeof(bool),
        typeof(ElementChrome),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    private TextBox? _titleEditor;
    private FrameworkElement? _titleHost;
    private ButtonBase? _foldButton;
    private ButtonBase? _taskCheck;

    public ElementChrome()
    {
        DataContextChanged += (_, e) => SetOwner(this, e.NewValue as CanvasItemViewModel);
        ContextMenu = new ContextMenu();
    }

    public static CanvasItemViewModel? GetOwner(DependencyObject element) => (CanvasItemViewModel?)element.GetValue(OwnerProperty);

    public static void SetOwner(DependencyObject element, CanvasItemViewModel? value) => element.SetValue(OwnerProperty, value);

    public static bool GetIsPreview(DependencyObject element) => (bool)element.GetValue(IsPreviewProperty);

    public static void SetIsPreview(DependencyObject element, bool value) => element.SetValue(IsPreviewProperty, value);

    /// <summary>The element view model shown by this chrome.</summary>
    public CanvasItemViewModel? Element => DataContext as CanvasItemViewModel;

    /// <summary>True when the event source is a control that handles its own clicks (editor, button, handle).</summary>
    public static bool IsInteractiveChild(DependencyObject? source, DependencyObject stopAt)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is ButtonBase or TextBoxBase or Thumb or Selector)
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (_titleEditor is not null)
        {
            _titleEditor.IsVisibleChanged -= OnTitleEditorVisibleChanged;
            _titleEditor.LostFocus -= OnTitleEditorLostFocus;
            _titleEditor.KeyDown -= OnTitleEditorKeyDown;
        }

        if (_titleHost is not null)
        {
            _titleHost.MouseLeftButtonDown -= OnTitleHostMouseDown;
        }

        if (_foldButton is not null)
        {
            _foldButton.Click -= OnFoldClick;
        }

        if (_taskCheck is not null)
        {
            _taskCheck.Click -= OnTaskCheckClick;
        }

        _titleEditor = GetTemplateChild("PART_TitleEditor") as TextBox;
        _titleHost = GetTemplateChild("PART_TitleHost") as FrameworkElement;
        _foldButton = GetTemplateChild("PART_FoldButton") as ButtonBase;
        _taskCheck = GetTemplateChild("PART_TaskCheck") as ButtonBase;

        if (_titleEditor is not null)
        {
            _titleEditor.IsVisibleChanged += OnTitleEditorVisibleChanged;
            _titleEditor.LostFocus += OnTitleEditorLostFocus;
            _titleEditor.KeyDown += OnTitleEditorKeyDown;
        }

        if (_titleHost is not null)
        {
            _titleHost.MouseLeftButtonDown += OnTitleHostMouseDown;
        }

        if (_foldButton is not null)
        {
            _foldButton.Click += OnFoldClick;
        }

        if (_taskCheck is not null)
        {
            _taskCheck.Click += OnTaskCheckClick;
        }
    }

    /// <summary>D19: clicking an editor or button inside an unselected card selects that card first (no drag).</summary>
    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (Element is { IsSelected: false, Host: { } host } element &&
            IsInteractiveChild(e.OriginalSource as DependencyObject, this))
        {
            host.SelectElement(element, additive: (Keyboard.Modifiers & ModifierKeys.Control) != 0);
        }
    }

    protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseRightButtonDown(e);
        if (Element is { IsSelected: false, Host: { } host } element)
        {
            host.SelectElement(element);
        }
    }

    /// <summary>Builds the context menu from the element's action descriptors each time it opens.</summary>
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        base.OnContextMenuOpening(e);
        if (Element is not { Host: { } host } element || ContextMenu is null)
        {
            e.Handled = true;
            return;
        }

        IReadOnlyList<ActionDescriptor> actions = element.GetActions(host.CreateActionContext(), ActionPlacement.ContextMenu);
        ActionMenuBuilder.Populate(ContextMenu, actions);
        if (ContextMenu.Items.Count == 0)
        {
            e.Handled = true;
        }
    }

    private void OnTitleHostMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && Element is { } element)
        {
            element.Host?.SelectElement(element);
            element.IsRenamingTitle = true;
            e.Handled = true;
        }
    }

    private void OnTitleEditorVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox tb)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            });
        }
    }

    private async void OnTitleEditorLostFocus(object sender, RoutedEventArgs e)
    {
        if (Element is not { } element || !element.IsRenamingTitle)
        {
            return;
        }

        element.IsRenamingTitle = false;
        if (element.Host is not null)
        {
            await element.Host.SaveElementTitleAsync(element);
        }
    }

    private async void OnTitleEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (Element is not { } element)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            element.IsRenamingTitle = false;
            if (element.Host is not null)
            {
                await element.Host.SaveElementTitleAsync(element);
            }

            FocusCanvas();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            element.Title = element.Model.Title;
            element.IsRenamingTitle = false;
            FocusCanvas();
        }
    }

    private async void OnFoldClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (Element is { Host: { } host } element)
        {
            await host.ToggleElementFoldAsync(element);
        }
    }

    private async void OnTaskCheckClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (Element is { Host: { } host } element)
        {
            await host.ToggleElementTaskDoneAsync(element);
        }
    }

    private void FocusCanvas()
    {
        DependencyObject? current = VisualTreeHelper.GetParent(this);
        while (current is not null)
        {
            if (current is UIElement { Focusable: true, IsVisible: true } focusable && current is not ElementChrome)
            {
                focusable.Focus();
                return;
            }

            current = VisualTreeHelper.GetParent(current);
        }
    }
}
