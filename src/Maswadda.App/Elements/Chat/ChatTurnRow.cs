using System.Windows;
using Maswadda.App.AskPads;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.Elements;

/// <summary>A question and its answer as both chats show them (ChatTurnTemplate).</summary>
public abstract class ChatTurnRow(string question) : ObservableObject
{
    private bool _isLast;

    public string Question { get; } = question;

    public FlowDirection QuestionDirection { get; } = DirectionOf(question);

    /// <summary>The answer, or what is written of it so far.</summary>
    public abstract string ShownText { get; }

    public bool HasShownText => ShownText.Length > 0;

    public FlowDirection Direction => DirectionOf(ShownText);

    /// <summary>What the model reasoned, live and after.</summary>
    public abstract ReasoningFold Reasoning { get; }

    /// <summary>What is going on, what was not read, or why there is no answer.</summary>
    public abstract string? Status { get; }

    public abstract bool IsWriting { get; }

    /// <summary>The answer as it goes to the pad; null until there is one.</summary>
    public abstract DraggedAnswer? Finished { get; }

    public bool IsFinished => Finished is not null;

    /// <summary>The row itself when it has more to show under the answer, else null.</summary>
    public virtual ChatTurnRow? Details => null;

    /// <summary>The last question of the chat.</summary>
    public bool IsNewest => _isLast;

    public bool CanRetry => _isLast && !IsWriting;

    /// <summary>Copies a turn's answer, or the code given (the CopyCommand of both chats).</summary>
    public static void Copy(object? copied, IClipboardPort? clipboard, INotificationCenter notifications)
    {
        if (((copied as ChatTurnRow)?.Finished?.Text ?? copied as string) is { Length: > 0 } text && clipboard is not null)
        {
            clipboard.SetText(text);
            notifications.Publish("Copied", $"{(copied is string ? "Code" : "Answer")} copied to the clipboard.", ToastSeverity.Success, NotificationCategory.Feature);
        }
    }

    /// <summary>Only the last question can be asked again.</summary>
    public static void MarkLast(IReadOnlyList<ChatTurnRow> turns)
    {
        for (int i = 0; i < turns.Count; i++)
        {
            turns[i]._isLast = i == turns.Count - 1;
            turns[i].OnPropertyChanged(nameof(IsNewest));
            turns[i].OnPropertyChanged(nameof(CanRetry));
        }
    }

    protected static FlowDirection DirectionOf(string text) =>
        ScriptDriftGuard.IsPrimarilyArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
}
