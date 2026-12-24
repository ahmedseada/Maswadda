using Maswadda.Application.Ports;

namespace Maswadda.Application.Voice;

/// <summary>Shared labels and fallbacks of the voice-experience capabilities.</summary>
public static class VoiceStudyReadinessText
{
    public static string Label(VoiceStudyCapability capability) => capability switch
    {
        VoiceStudyCapability.ReadAloudArabic => "Arabic voice",
        VoiceStudyCapability.ReadAloudEnglish => "English voice",
        VoiceStudyCapability.SpeechRecognition => "Voice answers",
        VoiceStudyCapability.AnswerMeaning => "Meaning match",
        VoiceStudyCapability.QuestionWriter => "AI questions",
        VoiceStudyCapability.AnswerJudge => "AI judge",
        _ => capability.ToString()
    };

    /// <summary>What still works without the capability.</summary>
    public static string Fallback(VoiceStudyCapability capability) => capability switch
    {
        VoiceStudyCapability.ReadAloudArabic or VoiceStudyCapability.ReadAloudEnglish =>
            "The tour still pans and shows each card's text as a caption (silent tour), and quiz questions are shown as text.",
        VoiceStudyCapability.SpeechRecognition => "Type your answers instead.",
        VoiceStudyCapability.AnswerMeaning => "Answers are not marked: the right answer is shown and you mark your own.",
        VoiceStudyCapability.QuestionWriter => "Flashcards come only from Q/A structure; long cards are shortened instead of summarised.",
        VoiceStudyCapability.AnswerJudge => "Answers are marked by meaning, without the judge.",
        _ => string.Empty
    };
}
