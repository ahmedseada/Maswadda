using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Services;

namespace Maswadda.App.Elements;

/// <summary>What a chat can be asked about, for the words of its empty state.</summary>
public enum ChatSubject
{
    SelectedCards,
    WholePad,
    ChangesToThePad,
    TheModelAlone
}

/// <summary>An empty chat: one line and three questions that fill the message box when clicked.</summary>
public sealed record ChatStart(string Line, IReadOnlyList<string> Examples, FlowDirection Direction, ICommand UseCommand)
{
    /// <summary>In Arabic when most of the pad's titles are.</summary>
    public static ChatStart For(ChatSubject subject, IEnumerable<string> titles, ChatMessageBox message)
    {
        ArgumentNullException.ThrowIfNull(message);
        bool arabic = ScriptDriftGuard.IsPrimarilyArabic(string.Join(' ', titles));
        (string line, string[] examples) = (subject, arabic) switch
        {
            (ChatSubject.SelectedCards, false) => ("Select cards or type @, then ask about them. The chat stays on this computer until the app closes.",
                new[] { "Summarize these cards", "What is missing here?", "Turn this into a short message" }),
            (ChatSubject.SelectedCards, true) => ("اختر بطاقات أو اكتب @ ثم اسأل عنها. تبقى المحادثة على هذا الجهاز حتى إغلاق التطبيق.",
                ["لخّص هذه البطاقات", "ما الذي ينقص هنا؟", "حوّل هذا إلى رسالة قصيرة"]),
            (ChatSubject.WholePad, false) => ("Ask about the cards of this pad. The answer names the cards it used. Everything stays on this computer, and small models can be wrong.",
                ["What did we decide?", "Which tasks are still open?", "What is the next date?"]),
            (ChatSubject.WholePad, true) => ("اسأل عن بطاقات هذه اللوحة. تذكر الإجابة البطاقات التي استخدمتها. يبقى كل شيء على هذا الجهاز، وقد تخطئ النماذج الصغيرة.",
                ["ماذا قررنا؟", "ما المهام التي لم تنتهِ بعد؟", "ما أقرب موعد؟"]),
            (ChatSubject.ChangesToThePad, false) => ("Ask for a change to this pad.",
                ["Add a task list with the next steps", "Colour the open tasks yellow", "Connect the cards that belong together"]),
            (ChatSubject.ChangesToThePad, true) => ("اطلب تغييرًا في هذه اللوحة.",
                ["أضف قائمة مهام بالخطوات التالية", "لوّن المهام المفتوحة بالأصفر", "اربط البطاقات المتعلقة ببعضها"]),
            (_, false) => ("Ask the model alone, without your cards. Small models can be wrong.",
                ["Write a polite reminder", "Give me five names for a project", "Explain a budget in simple words"]),
            (_, true) => ("اسأل النموذج وحده، من دون بطاقاتك. وقد تخطئ النماذج الصغيرة.",
                ["اكتب رسالة تذكير مهذبة", "اقترح خمسة أسماء لمشروع", "اشرح الميزانية بكلمات بسيطة"])
        };
        return new ChatStart(line, examples, arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, new RelayCommand<string>(text => message.Fill(text ?? string.Empty)));
    }
}
