using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.Application.Variables;

namespace Maswadda.App.Variables;

/// <summary>What <see cref="VariableOffer"/> shows. It never takes the keyboard: the text box passes its keys on.</summary>
public partial class VariableOfferList : UserControl
{
    public VariableOfferList() => InitializeComponent();

    public event Action<object>? Picked;

    public object? Selected => Rows.SelectedItem;

    public object? First => Rows.Items.Count > 0 ? Rows.Items[0] : null;

    /// <summary>
    /// With <paramref name="chooses"/> a known name is chosen at once; "New variable…" alone never is, so Enter still means
    /// what it does in the text.
    /// </summary>
    public void Show(IReadOnlyList<object> rows, bool hasNoVariables, bool chooses = true)
    {
        NoneYet.Visibility = hasNoVariables ? Visibility.Visible : Visibility.Collapsed;
        // Building the lines is most of what a key costs here, and the next letter often leaves them the same.
        if (Rows.ItemsSource is not IReadOnlyList<object> shown || !shown.SequenceEqual(rows))
        {
            Rows.ItemsSource = rows;
        }

        Rows.SelectedIndex = chooses && rows.Count > 0 && rows[0] is VariableRow ? 0 : -1;
        if (rows.Count > PadVariables.MaxQuickWords)
        {
            Rows.ScrollIntoView(rows[0]);
        }
    }

    /// <param name="canLeave">Going up from the first line chooses none again.</param>
    public void Move(int by, bool canLeave = false)
    {
        if (Rows.Items.Count > 0)
        {
            Rows.SelectedIndex = Math.Clamp(Rows.SelectedIndex + by, canLeave ? -1 : 0, Rows.Items.Count - 1);
            Rows.ScrollIntoView(Rows.SelectedItem ?? Rows.Items[0]);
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
