using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>Code-behind for Spotlight / Dynamic Island <see cref="QuickOpenOverlay"/>.</summary>
public partial class QuickOpenOverlay : UserControl
{
    private QuickOpenViewModel? _viewModel;
    private QuickOpenEntry? _pressed;

    public QuickOpenOverlay()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Opened -= OnPaletteOpened;
        }

        _viewModel = e.NewValue as QuickOpenViewModel;
        if (_viewModel is not null)
        {
            _viewModel.Opened += OnPaletteOpened;
        }
    }

    private void OnPaletteOpened(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            PaletteInputBox.Focus();
            PaletteInputBox.CaretIndex = PaletteInputBox.Text?.Length ?? 0;
        });
    }

    private void OnPaletteInputKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_viewModel.IsAskMode && _viewModel.Ask is { } ask)
        {
            if (e.Key == Key.Enter)
            {
                _ = ask.SubmitAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ask.CancelCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.Down)
        {
            _viewModel.MoveSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            _viewModel.MoveSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _viewModel.ExecuteSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.Close();
            e.Handled = true;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResultsListBox.SelectedItem is { } selected)
        {
            ResultsListBox.ScrollIntoView(selected);
        }
    }

    private QuickOpenEntry? EntryAt(object source) =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(ResultsListBox, element) is ListBoxItem item ? item.DataContext as QuickOpenEntry : null;

    private void OnResultMouseDown(object sender, MouseButtonEventArgs e) => _pressed = EntryAt(e.OriginalSource);

    /// <summary>The list may have changed since the button went down: only the row that was pressed runs.</summary>
    private void OnResultMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is not null && EntryAt(e.OriginalSource) is { } entry && _pressed?.IsSameAs(entry) == true)
        {
            _viewModel.ExecuteEntry(entry);
            e.Handled = true;
        }
    }

    private void OnScrimMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            _viewModel?.Close();
            e.Handled = true;
        }
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
