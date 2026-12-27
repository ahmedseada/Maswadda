using System.Windows;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>The "When…" editor (<see cref="CardHookViewModel"/>).</summary>
public partial class CardHookWindow : Window
{
    public CardHookWindow(CardHookViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        OnText.FlowDirection = TextDirectionRules.IsPrimarilyArabic(viewModel.On) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        viewModel.CloseRequested += Close;
        Closed += (_, _) => viewModel.Dispose();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
