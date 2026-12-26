using System.Windows.Controls;

namespace Maswadda.App.Controls;

/// <summary>An answer while it is written; the DataContext is an <see cref="ViewModels.AnswerPreview"/>.</summary>
public partial class LiveAnswer : UserControl
{
    public LiveAnswer()
    {
        InitializeComponent();
    }
}
