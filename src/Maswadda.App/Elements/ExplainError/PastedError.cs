using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Elements;

/// <summary>A text pasted into a box: alone, and the whole box as it would be with it.</summary>
public sealed record PastedError(string Text, string Whole)
{
    /// <summary>Gets what is pasted into a text box, instead of the box.</summary>
    public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
        "Command", typeof(ICommand), typeof(PastedError), new PropertyMetadata(null, OnCommandChanged));

    public static ICommand? GetCommand(DependencyObject d) => (ICommand?)d.GetValue(CommandProperty);

    public static void SetCommand(DependencyObject d, ICommand? value) => d.SetValue(CommandProperty, value);

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBox box)
        {
            DataObject.RemovePastingHandler(box, OnPasting);
            if (e.NewValue is not null)
            {
                DataObject.AddPastingHandler(box, OnPasting);
            }
        }
    }

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is TextBox { IsReadOnly: false } box && GetCommand(box) is { } command
            && e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, autoConvert: true) && e.SourceDataObject.GetData(DataFormats.UnicodeText, autoConvert: true) is string text)
        {
            e.CancelCommand();
            string now = LongText.WholeOf(box);
            command.Execute(new PastedError(text, now[..box.SelectionStart] + text + now[(box.SelectionStart + box.SelectionLength)..]));
        }
    }
}
