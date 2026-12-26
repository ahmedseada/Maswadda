using System.Windows.Controls;
using Maswadda.App.ViewModels.Ai;

namespace Maswadda.App.Controls.Ai;

/// <summary>Picks an installed chat model for one use of a feature.</summary>
public partial class ChatModelChoice : UserControl
{
    public ChatModelChoice() => InitializeComponent();

    // The words on how each model fits come when somebody looks at them.
    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            await ((DataContext as ChatModelChoiceViewModel)?.ListAsync(withFits: true) ?? Task.CompletedTask);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The names stay; the next opening tries again.
            System.Diagnostics.Trace.TraceWarning($"The installed models could not be read: {ex}");
        }
    }
}
