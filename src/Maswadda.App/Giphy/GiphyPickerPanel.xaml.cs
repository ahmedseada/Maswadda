using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.Application.Giphy;

namespace Maswadda.App.Giphy;

/// <summary>
/// Self-contained GIPHY picker UI (hosted by <see cref="GiphyPickerWindow"/>, or any other host). Handles keyboard
/// navigation, infinite scroll and loading previews only for the tiles that are on screen.
/// </summary>
public partial class GiphyPickerPanel : UserControl
{
    private readonly DispatcherTimer _visibleTilesTimer;
    private GiphyPickerViewModel? _viewModel;

    public GiphyPickerPanel()
    {
        InitializeComponent();
        _visibleTilesTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => LoadVisiblePreviews(), Dispatcher);
        _visibleTilesTimer.Stop();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => _visibleTilesTimer.Stop();
    }

    /// <summary>Puts the caret in the search box (Ctrl+F, and when the picker opens).</summary>
    public void FocusSearch()
    {
        if (_viewModel?.ShowKeyPanel == true)
        {
            ApiKeyBox.Focus();
            return;
        }

        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Results.CollectionChanged -= OnResultsChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = e.NewValue as GiphyPickerViewModel;
        if (_viewModel is not null)
        {
            _viewModel.Results.CollectionChanged += OnResultsChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GiphyPickerViewModel.ApiKeyInput) && _viewModel?.ApiKeyInput.Length == 0 && ApiKeyBox.Password.Length > 0)
        {
            ApiKeyBox.Clear();
        }
        else if (e.PropertyName == nameof(GiphyPickerViewModel.ShowResults) && _viewModel?.ShowResults == true)
        {
            ScheduleVisibleTiles();
        }
    }

    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset && ResultsList.Items.Count == 0)
        {
            GetScrollViewer(ResultsList)?.ScrollToTop();
        }

        ScheduleVisibleTiles();
    }

    private void OnResultsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        ScheduleVisibleTiles();
        if (_viewModel is not null && e.ExtentHeight > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 160 &&
            _viewModel.LoadMoreCommand.CanExecute(null))
        {
            _viewModel.LoadMoreCommand.Execute(null);
        }
    }

    private void ScheduleVisibleTiles()
    {
        _visibleTilesTimer.Stop();
        _visibleTilesTimer.Start();
    }

    /// <summary>Lazy loading: only tiles intersecting the viewport (plus one row of margin) download their preview.</summary>
    private void LoadVisiblePreviews()
    {
        _visibleTilesTimer.Stop();
        if (_viewModel is null || !ResultsList.IsVisible)
        {
            return;
        }

        ScrollViewer? viewer = GetScrollViewer(ResultsList);
        if (viewer is null)
        {
            return;
        }

        var viewport = new Rect(0, -120, viewer.ViewportWidth, viewer.ViewportHeight + 240);
        var visible = new List<GiphyTileViewModel>();
        foreach (object item in ResultsList.Items)
        {
            if (item is not GiphyTileViewModel tile ||
                ResultsList.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container ||
                !container.IsVisible)
            {
                continue;
            }

            Rect bounds = container.TransformToAncestor(viewer).TransformBounds(new Rect(container.RenderSize));
            if (viewport.IntersectsWith(bounds))
            {
                visible.Add(tile);
            }
        }

        if (visible.Count > 0)
        {
            _ = _viewModel.EnsurePreviewsAsync(visible);
        }

        // A short first page may not fill the grid: fetch more so scrolling is possible.
        if (viewer.ExtentHeight <= viewer.ViewportHeight + 1 && _viewModel.LoadMoreCommand.CanExecute(null))
        {
            _viewModel.LoadMoreCommand.Execute(null);
        }
    }

    private void OnPanelPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.Escape:
                _viewModel.CloseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.F when ctrl:
                FocusSearch();
                e.Handled = true;
                break;
            case Key.D1 or Key.NumPad1 when ctrl:
                _viewModel.SelectedKind = GiphyMediaKind.Gif;
                e.Handled = true;
                break;
            case Key.D2 or Key.NumPad2 when ctrl:
                _viewModel.SelectedKind = GiphyMediaKind.Sticker;
                e.Handled = true;
                break;
            case Key.D3 or Key.NumPad3 when ctrl:
                _viewModel.SelectedKind = GiphyMediaKind.VideoSticker;
                e.Handled = true;
                break;
            case Key.Down when SearchBox.IsKeyboardFocused:
                FocusResults();
                e.Handled = true;
                break;
            case Key.Enter when SearchBox.IsKeyboardFocused:
                if (_viewModel.SearchNowCommand.CanExecute(null))
                {
                    _viewModel.SearchNowCommand.Execute(null);
                }

                e.Handled = true;
                break;
        }
    }

    private void FocusResults()
    {
        if (ResultsList.Items.Count == 0)
        {
            return;
        }

        if (ResultsList.SelectedIndex < 0)
        {
            ResultsList.SelectedIndex = 0;
        }

        ResultsList.UpdateLayout();
        if (ResultsList.ItemContainerGenerator.ContainerFromIndex(ResultsList.SelectedIndex) is ListBoxItem container)
        {
            container.Focus();
        }
    }

    private void OnResultsKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (e.Key == Key.Enter && _viewModel.InsertCommand.CanExecute(null))
        {
            _viewModel.InsertCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && ResultsList.SelectedIndex >= 0 && IsInFirstRow(ResultsList.SelectedIndex))
        {
            FocusSearch();
            e.Handled = true;
        }
    }

    private bool IsInFirstRow(int index)
    {
        if (ResultsList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container ||
            ResultsList.ItemContainerGenerator.ContainerFromIndex(0) is not FrameworkElement first)
        {
            return index == 0;
        }

        double top = container.TransformToAncestor(ResultsList).Transform(new Point()).Y;
        double firstTop = first.TransformToAncestor(ResultsList).Transform(new Point()).Y;
        return Math.Abs(top - firstTop) < 1;
    }

    private void OnResultsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is null || e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        ListBoxItem? container = FindAncestor<ListBoxItem>(source);
        if (container?.DataContext is GiphyTileViewModel tile && _viewModel.InsertCommand.CanExecute(tile))
        {
            _viewModel.InsertCommand.Execute(tile);
            e.Handled = true;
        }
    }

    private void OnDescribeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel?.SuggestCommand.CanExecute(null) == true)
        {
            _viewModel.SuggestCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnApiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.ApiKeyInput = ApiKeyBox.Password;
        }
    }

    private void OnApiKeyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _viewModel?.SaveKeyCommand.CanExecute(null) == true)
        {
            _viewModel.SaveKeyCommand.Execute(null);
            ApiKeyBox.Clear();
            e.Handled = true;
        }
    }

    private static ScrollViewer? GetScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            ScrollViewer? found = GetScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindAncestor<T>(DependencyObject source) where T : DependencyObject
    {
        DependencyObject? current = source;
        while (current is not null and not T)
        {
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }

        return current as T;
    }
}
