using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.CanvasIntelligence;
using Maswadda.App.ViewModels;

namespace Maswadda.App.Controls;

/// <summary>Slide-over drawer hosting Idrak AI Workbench tools (Scratchpad-to-Code, FIM, Bullets, MCP, Model Catalog).</summary>
public partial class AiWorkbenchDrawer : UserControl
{
    public AiWorkbenchDrawer()
    {
        InitializeComponent();
    }

    // WAVE2-MERGE: E2/B1 — K1 entry buttons; render them from CanvasIntelligenceActions (AiWorkbench placement).
    private void OnCanvasIntelligenceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }
            || Window.GetWindow(this)?.DataContext is not MainViewModel { CanvasIntelligence: { } intelligence })
        {
            return;
        }

        ICommand command = tag switch
        {
            "toc" => intelligence.InsertTableOfContentsCommand,
            "duplicates" => intelligence.FindDuplicatesNowCommand,
            "autofile" => intelligence.AutoFileSelectedNowCommand,
            _ => intelligence.OrganizeNowCommand
        };
        command.Execute(null);
    }
}
