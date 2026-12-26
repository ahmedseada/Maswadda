using System.Windows.Controls;
using System.Windows.Threading;

namespace Maswadda.App.Mcp;

/// <summary>The MCP section of the AI workbench (bound to <see cref="McpWorkbenchViewModel"/>).</summary>
public partial class McpWorkbenchPanel : UserControl
{
    public McpWorkbenchPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is McpWorkbenchViewModel before)
            {
                before.ServersAsked -= ShowServersSoon;
            }

            if (e.NewValue is McpWorkbenchViewModel now)
            {
                now.ServersAsked += ShowServersSoon;
            }
        };
    }

    // After the layout: the drawer was closed until now.
    private void ShowServersSoon() => Dispatcher.BeginInvoke(ShowServers, DispatcherPriority.Loaded);

    /// <summary>Scrolls to the servers, with the keyboard where a new one is typed.</summary>
    private void ShowServers()
    {
        ServersTitle.BringIntoView();
        NewServer.Focus();
    }
}
