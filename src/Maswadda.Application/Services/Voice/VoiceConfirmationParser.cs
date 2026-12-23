namespace Maswadda.Application.Services.Voice;

/// <summary>A spoken answer to "Run this?".</summary>
public enum VoiceConfirmation
{
    Unknown = 0,
    Yes = 1,
    No = 2
}

/// <summary>
/// Reads a spoken yes/no in English or Arabic ("yes", "run", "go ahead", "نعم", "أيوه", "نفّذ" / "no", "cancel",
/// "لا", "إلغاء"). A negation decides ("don't run", "do not"); an answer with both a yes and a no word ("yes, no")
/// is <see cref="VoiceConfirmation.Unknown"/> so the app asks again.
/// </summary>
public static class VoiceConfirmationParser
{
    // Multi-word answers are matched first and removed, so "لا بأس" (no problem) is a yes and "don't run" a no.
    private static readonly (string Phrase, VoiceConfirmation Answer)[] Phrases =
    [
        ("never mind", VoiceConfirmation.No),
        ("not now", VoiceConfirmation.No),
        ("do not", VoiceConfirmation.No),
        ("don't", VoiceConfirmation.No),
        ("dont", VoiceConfirmation.No),
        ("لا باس", VoiceConfirmation.Yes),
        ("مش عايز", VoiceConfirmation.No),
        ("مو لازم", VoiceConfirmation.No),
        ("do it", VoiceConfirmation.Yes),
        ("go ahead", VoiceConfirmation.Yes),
        ("of course", VoiceConfirmation.Yes),
        ("sounds good", VoiceConfirmation.Yes),
        ("that's right", VoiceConfirmation.Yes),
        ("on it", VoiceConfirmation.Yes)
    ];

    private static readonly HashSet<string> YesWords = new(StringComparer.Ordinal)
    {
        "yes", "yeah", "yep", "yup", "ya", "yea", "sure", "ok", "okay", "run", "confirm", "confirmed", "proceed",
        "execute", "go", "correct", "right", "affirmative", "absolutely", "definitely", "apply", "start",
        "نعم", "ايوه", "ايوا", "ايو", "اه", "اجل", "بلي", "تمام", "موافق", "نفذ", "نفذه", "شغل", "شغله", "اكيد",
        "طيب", "حسنا", "يلا", "طبعا", "ماشي", "اوكي"
    };

    private static readonly HashSet<string> NoWords = new(StringComparer.Ordinal)
    {
        "no", "nope", "nah", "cancel", "stop", "abort", "never", "negative", "wrong", "not", "dismiss", "discard",
        "لا", "لاء", "كلا", "ابدا", "الغاء", "الغي", "الغ", "الغيه", "توقف", "وقف", "بلاش", "كنسل", "مش", "ارجع"
    };

    public static VoiceConfirmation Parse(string? spoken)
    {
        string text = $" {VoiceTextNormalizer.Normalize(spoken)} ";
        if (string.IsNullOrWhiteSpace(text))
        {
            return VoiceConfirmation.Unknown;
        }

        bool yes = false;
        bool no = false;
        foreach ((string phrase, VoiceConfirmation answer) in Phrases)
        {
            string key = $" {phrase} ";
            if (text.Contains(key, StringComparison.Ordinal))
            {
                if (answer == VoiceConfirmation.No)
                {
                    return VoiceConfirmation.No; // a negation decides: "don't run", "do not go ahead"
                }

                yes = true;
                text = text.Replace(key, " ", StringComparison.Ordinal);
            }
        }

        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            yes |= YesWords.Contains(word);
            no |= NoWords.Contains(word);
        }

        return (yes, no) switch
        {
            (true, false) => VoiceConfirmation.Yes,
            (false, true) => VoiceConfirmation.No,
            _ => VoiceConfirmation.Unknown
        };
    }
}
