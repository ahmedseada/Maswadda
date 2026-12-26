using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Variables;

/// <summary>What <see cref="VariableOffer"/> shows. It never takes the keyboard: the text box passes its keys on.</summary>
public partial class VariableOfferList : UserControl
{
    public VariableOfferList() => InitializeComponent();

    public event Action<object>? Picked;

    public object? Selected => Rows.SelectedItem;

    /// <summary>
    /// With <paramref name="chooses"/> a known name is chosen at once; "New variable…" alone never is, so Enter still means
    /// what it does in the text.
    /// </summary>
    public void Show(IReadOnlyList<object> rows, bool hasNoVariables, bool chooses = true)
    {
        NoneYet.Visibility = hasNoVariables ? Visibility.Visible : Visibility.Collapsed;
        Rows.ItemsSource = rows;
        Rows.SelectedIndex = chooses && rows.Count > 0 && rows[0] is VariableRow ? 0 : -1;
        if (rows.Count > 0)
        {
            Rows.ScrollIntoView(rows[0]);
        }
    }

    public void Move(int by)
    {
        if (Rows.Items.Count > 0)
        {
            Rows.SelectedIndex = Math.Clamp(Rows.SelectedIndex + by, 0, Rows.Items.Count - 1);
            Rows.ScrollIntoView(Rows.SelectedItem);
        }
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Rows, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: { } row })
        {
            e.Handled = true;
            Picked?.Invoke(row);
        }
    }
}
