using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>A choice of "When…" (<see cref="HookPickerViewModel"/>): the arrow keys and Enter work while the user types.</summary>
public partial class HookPicker : UserControl
{
    private TextBox? _search;
    private ListBox? _choices;

    public HookPicker() => InitializeComponent();

    private HookPickerViewModel? Picker => DataContext as HookPickerViewModel;

    private void OnFaceClick(object sender, RoutedEventArgs e)
    {
        if (Picker is { } picker)
        {
            picker.IsOpen = true;
        }
    }

    private void OnOpened(object? sender, EventArgs e) => _search?.Focus();

    private void OnSearchLoaded(object sender, RoutedEventArgs e)
    {
        _search = (TextBox)sender;
        _search.Focus();
    }

    private void OnChoicesLoaded(object sender, RoutedEventArgs e) => _choices = (ListBox)sender;

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement((ListBox)sender, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: PickRow row })
        {
            Choose(row);
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                Move(e.Key == Key.Down ? 1 : -1);
                break;
            case Key.Enter:
                Choose(_choices?.SelectedItem as PickRow ?? Picker?.Rows.FirstOrDefault(r => r.CanChoose));
                break;
            case Key.Escape when Picker is { } picker:
                picker.IsOpen = false; // and not the window
                Face.Focus();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void Move(int step)
    {
        if (_choices is null)
        {
            return;
        }

        for (int at = _choices.SelectedIndex + step; at >= 0 && at < _choices.Items.Count; at += step)
        {
            if (_choices.Items[at] is PickRow { CanChoose: true } row)
            {
                _choices.SelectedIndex = at;
                _choices.ScrollIntoView(row);
                return;
            }
        }
    }

    private void Choose(PickRow? row)
    {
        if (row is { CanChoose: true } && Picker is { } picker)
        {
            Face.Focus();
            _ = picker.ChooseAsync(row);
        }
    }
}
