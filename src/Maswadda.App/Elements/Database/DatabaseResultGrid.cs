using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Maswadda.Application.Databases;

namespace Maswadda.App.Elements;

/// <summary>The rows of a query: makes one column per column of the result, because their number is known only then.</summary>
public sealed class DatabaseResultGrid : DataGrid
{
    public static readonly DependencyProperty ResultProperty = DependencyProperty.Register(
        nameof(Result), typeof(DatabaseResult), typeof(DatabaseResultGrid), new PropertyMetadata(null, (d, _) => ((DatabaseResultGrid)d).Rebuild()));

    /// <summary>Look of a cell's text; NULL gets a look of its own on top of it.</summary>
    public static readonly DependencyProperty CellTextStyleProperty = DependencyProperty.Register(
        nameof(CellTextStyle), typeof(Style), typeof(DatabaseResultGrid), new PropertyMetadata(null, (d, _) => ((DatabaseResultGrid)d).Rebuild()));

    public static readonly DependencyProperty ColumnHeaderTemplateProperty = DependencyProperty.Register(
        nameof(ColumnHeaderTemplate), typeof(DataTemplate), typeof(DatabaseResultGrid), new PropertyMetadata(null, (d, _) => ((DatabaseResultGrid)d).Rebuild()));

    public DatabaseResultGrid()
    {
        AutoGenerateColumns = false;
        IsReadOnly = true;
        CanUserAddRows = false;
        CanUserDeleteRows = false;
        CanUserSortColumns = false;
        SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
        ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader;
        EnableRowVirtualization = true;
        EnableColumnVirtualization = true;
    }

    public DatabaseResult? Result
    {
        get => (DatabaseResult?)GetValue(ResultProperty);
        set => SetValue(ResultProperty, value);
    }

    public Style? CellTextStyle
    {
        get => (Style?)GetValue(CellTextStyleProperty);
        set => SetValue(CellTextStyleProperty, value);
    }

    public DataTemplate? ColumnHeaderTemplate
    {
        get => (DataTemplate?)GetValue(ColumnHeaderTemplateProperty);
        set => SetValue(ColumnHeaderTemplateProperty, value);
    }

    private void Rebuild()
    {
        ItemsSource = null;
        Columns.Clear();
        if (Result is not { } result)
        {
            return;
        }

        for (int i = 0; i < result.Columns.Count; i++)
        {
            string path = $"[{i}]";
            var style = new Style(typeof(TextBlock), CellTextStyle);
            var isNull = new DataTrigger { Binding = new Binding(path), Value = null };
            isNull.Setters.Add(new Setter(TextBlock.FontStyleProperty, FontStyles.Italic));
            isNull.Setters.Add(new Setter(OpacityProperty, 0.5));
            style.Triggers.Add(isNull);
            Columns.Add(new DataGridTextColumn
            {
                Header = result.Columns[i],
                HeaderTemplate = ColumnHeaderTemplate,
                Binding = new Binding(path) { Mode = BindingMode.OneTime, TargetNullValue = "NULL" },
                ElementStyle = style,
                MaxWidth = 420
            });
        }

        ItemsSource = result.Rows;
    }
}
