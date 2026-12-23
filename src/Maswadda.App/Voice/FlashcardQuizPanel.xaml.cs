using System.Windows.Controls;
using System.Windows.Input;

namespace Maswadda.App.Voice;

/// <summary>The oral flashcard quiz panel (L4.13).</summary>
public partial class FlashcardQuizPanel : UserControl
{
    public FlashcardQuizPanel()
    {
        InitializeComponent();
    }

    private void OnAnswerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not FlashcardQuizViewModel quiz)
        {
            return;
        }

        ICommand command = quiz.HasResult ? quiz.NextCommand : quiz.CheckAnswerCommand;
        if (command.CanExecute(null))
        {
            command.Execute(null);
            e.Handled = true;
        }
    }
}
