using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Search;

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
        Loaded += OnFirstLoaded;
    }

    /// <summary>
    /// The very first box and row take several times as long as later ones. They are made once while the window has nothing to
    /// do, so the first opening shows all its rows at once as quickly as any other.
    /// </summary>
    private async void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (IsVisible)
        {
            return;
        }

        ((UIElement)Content).Measure(new Size(640, 600));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var entry = new QuickOpenEntry(QuickOpenKind.Element, "NOTE", "Title", "Text", "Ctrl+N", () => { })
        {
            Heading = "Cards",
            Detail = "Pad",
            Snippet = new TextHighlight("Some ", "text", " of a card")
        };
        new ListBoxItem
        {
            DataContext = entry,
            Content = entry,
            Style = ResultsListBox.ItemContainerStyle,
            ContentTemplate = ResultsListBox.ItemTemplate
        }.Measure(new Size(620, 100));
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Opened -= OnPaletteOpened;
            _viewModel.RowsChanged -= OnRowsChanged;
        }

        _viewModel = e.NewValue as QuickOpenViewModel;
        if (_viewModel is not null)
        {
            _viewModel.Opened += OnPaletteOpened;
            _viewModel.RowsChanged += OnRowsChanged;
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

    /// <summary>
    /// New rows get their texts only after their first layout, so it is done here: in the layout of the next frame they would
    /// show for one frame with the wrong height.
    /// </summary>
    private void OnRowsChanged(object? sender, bool isNewText)
    {
        ResultsListBox.UpdateLayout();
        if (isNewText && ResultsListBox.Items.Count > 0)
        {
            ShowRow(ResultsListBox.Items[0]); // it may be the same row as before while the list is scrolled down
        }
    }

    private void ShowRow(object row)
    {
        // Asking for a row that is in view already would cost another layout.
        if (!ReferenceEquals(row, ResultsListBox.Items[0]) || FolderTreePanel.Find<ScrollViewer>(ResultsListBox)?.VerticalOffset > 0)
        {
            ResultsListBox.ScrollIntoView(row);
        }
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
            ShowRow(selected);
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
