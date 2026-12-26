using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;

namespace Maswadda.App.Services.Voice;

/// <summary>
/// Voice commands' view of the app's commands until F's action registry lands: the command palette's entries
/// (<see cref="MainViewModel.BuildCommandEntries"/>) with spoken synonyms and Arabic phrases, and Quick Open as the
/// fallback for words that match no command.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: replace with an IVoiceActionSource over F's ActionDescriptor registry (each descriptor carries its own
/// keywords and Arabic label, so the <see cref="Phrases"/> table below moves into the descriptors), and with B1's Quick
/// Open "open with query" for <see cref="IVoiceQuickOpenPort"/>. Delete this file then.
/// </remarks>
public sealed class QuickOpenVoiceActionSource : IVoiceActionSource, IVoiceQuickOpenPort
{
    // Other ways to say each palette command (keyed by its current title).
    private static readonly Dictionary<string, string[]> Phrases = new(StringComparer.Ordinal)
    {
        ["Theme: Cycle Light / Dark / Dracula"] = ["change theme", "switch theme", "next theme", "dark mode", "light mode", "غير السمة", "تغيير السمة", "الوضع الداكن", "الوضع الفاتح"],
        ["Export Scratchpad as PNG Image"] = ["export png", "export image", "export pad", "save as image", "صدر صورة", "تصدير صورة", "تصدير كصورة"],
        ["Fold All Elements"] = ["fold all", "collapse all", "طي الكل", "اطو الكل"],
        ["Unfold All Elements"] = ["unfold all", "expand all", "افتح الكل", "توسيع الكل"],
        ["Fit Selection: the selected cards in view"] = ["fit selection", "zoom to selection", "ملاءمة المحدد"],
        ["Fit Pad: all cards in view"] = ["fit to screen", "fit all", "zoom to fit", "show everything", "ملاءمة الشاشة", "اعرض الكل", "ملاءمة"],
        ["New Note"] = ["new note", "new text", "add note", "note", "ملاحظة جديدة", "نص جديد", "ملاحظة"],
        ["New Code"] = ["new code", "code snippet", "code block", "كود جديد", "مقطع كود"],
        ["New List"] = ["new list", "new bullets", "bullet list", "bullets", "قائمة جديدة", "قائمة نقطية"],
        ["New Task List"] = ["new task list", "new checklist", "task list", "todo list", "to do list", "قائمة مهام", "مهام جديدة"],
        ["New Tree View"] = ["new tree", "tree view", "outline", "شجرة جديدة", "مخطط شجري"],
        ["New Date & Time"] = ["new timer", "timer", "مؤقت جديد"],
        ["New Web Link"] = ["new link", "web link", "رابط جديد"],
        ["New Folder"] = ["folder shortcut", "اختصار مجلد"],
        ["New Shortcut"] = ["app", "app shortcut", "application shortcut", "اختصار تطبيق"],
        ["New Pad Portal"] = ["pad link", "link pad", "portal", "رابط مسودة"],
        ["New Folder Group (Sidebar)"] = ["new folder", "new group", "مجلد جديد"],
        ["Open Idrak AI Workbench"] = ["ai workbench", "open workbench", "open ai", "منضدة الذكاء", "افتح الذكاء الاصطناعي"],
        ["Open Settings & AI Preferences"] = ["open settings", "settings", "preferences", "الإعدادات", "افتح الإعدادات"]
    };

    private readonly MainViewModel _main;

    public QuickOpenVoiceActionSource(MainViewModel main)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
    }

    /// <inheritdoc />
    public IReadOnlyList<VoiceActionCandidate> GetActions()
    {
        // The narrated tour and flashcard quiz bring their own spoken phrases (TOUR / QUIZ palette entries are skipped
        // here so each action is offered once).
        IEnumerable<VoiceActionCandidate> palette = _main.BuildCommandEntries()
            .Where(e => e.Kind == QuickOpenKind.Command && e.Badge is not (MainWindow.VoiceCommandBadge or "TOUR" or "QUIZ"))
            .Select(e => new VoiceActionCandidate(
                e.Title,
                e.Title,
                Phrases.GetValueOrDefault(e.Title, []),
                e.ExecuteAction,
                Group: e.Subtitle));
        return [.. palette, .. _main.Voice?.VoiceCandidates() ?? []];
    }

    /// <inheritdoc />
    public void OpenWithQuery(string query) => _main.OpenQuickOpenWithQuery(query);
}
