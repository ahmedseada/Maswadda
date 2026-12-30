using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;

namespace Maswadda.App.Elements;

/// <summary>The environment variables of a Deploy card: one list, each with a name, a box and Set.</summary>
public partial class DeployVariablesWindow : Window
{
    private readonly DeployVariablesViewModel _viewModel;

    public DeployVariablesWindow(DeployVariablesViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = viewModel;
        DataObject.AddPastingHandler(this, OnPasting);
        if (viewModel.IsBeforeDeploy)
        {
            SetAll.Style = (Style)FindResource("PrimaryAccentButtonStyle");
        }

        viewModel.CloseRequested += (_, _) => Close();
        Loaded += OnLoaded;
        Closed += (_, _) => viewModel.Close();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.LoadAsync();
        UpdateLayout();
        MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    /// <summary>Several lines go to their rows; one value goes into its box as usual.</summary>
    private void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is string text && (text.Trim().Contains('\n', StringComparison.Ordinal) || ReferenceEquals(e.OriginalSource, NewName)) && text.Contains('=', StringComparison.Ordinal) && _viewModel.Fill(text))
        {
            e.CancelCommand();
        }
    }

    private void OnValueKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ((FrameworkElement)sender).DataContext is VariableRowViewModel row)
        {
            e.Handled = true;
            row.SetCommand.Execute(null);
        }
    }

    private void OnNewNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _viewModel.AddCommand.Execute(null);
        }
    }

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // The boxes have the usual menu for text.
        if (e.OriginalSource is DependencyObject source && !ReferenceEquals(sender, source) && IsInBox(source))
        {
            return;
        }

        if (sender is FrameworkElement { ContextMenu: { } menu, DataContext: VariableRowViewModel row })
        {
            ActionMenuBuilder.Populate(menu, row.Actions());
        }
    }

    private static bool IsInBox(DependencyObject source)
    {
        for (DependencyObject? at = source; at is not null and not Grid { ContextMenu: not null }; at = at is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (at is TextBox or PasswordBox)
            {
                return true;
            }
        }

        return false;
    }
}
