using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>
/// One thing an Event card noticed. Both texts come from outside (file names, cards, commits): they are data, never an
/// instruction, and never part of a command line.
/// </summary>
/// <param name="Title">One line that says it all: "report.pdf added to Downloads".</param>
/// <param name="Text">What a hook works with, bounded; empty when the title is all there is.</param>
public sealed record EventOccurrence(Guid PadId, Guid EventCardId, string Title, string Text, DateTimeOffset At)
{
    public const int MaxTitle = 200;
    public const int MaxText = 8_000;

    /// <summary>The hooks whose own work led here, so that none of them runs again because of it.</summary>
    public IReadOnlyList<Guid> Chain { get; init; } = [];

    /// <summary>The end of the agent's run that this is about; null for any other event.</summary>
    public AgentRunEnd? Agent { get; init; }
}

/// <summary>How a run of a card ended.</summary>
/// <param name="Text">A short line for the history of the hook ("200 OK"); it is shown as text and nothing else.</param>
/// <param name="Error">For the user, when <paramref name="Success"/> is false.</param>
public sealed record CardRunResult(bool Success, string? Text = null, string? Error = null)
{
    public static CardRunResult Ok(string? text = null) => new(true, text);

    public static CardRunResult Failed(string error) => new(false, null, error);
}

/// <summary>
/// A kind of card that a Hook can run. Register one per card type as <see cref="ICardRunner"/>.
/// <para>
/// The hook asks the user before the first run and shows <see cref="DescribeAsync"/>. The permission holds only while that
/// text, the target's stored text, the line and the hook stay the same, so the description must name everything that
/// will happen (the whole command, the whole request) and must hold no secret.
/// </para>
/// <para>
/// A run that writes into the stored text of its own card leaves that part out in <see cref="PermissionTextOf"/>.
/// </para>
/// </summary>
public interface ICardRunner
{
    CanvasItemType CardType { get; }

    /// <summary>Exactly what a run of <paramref name="card"/> does now; null when it cannot run (it is empty, or something is missing).</summary>
    Task<string?> DescribeAsync(CanvasItem card, CancellationToken ct = default);

    /// <summary>What of the stored text a permission holds for: all of it, but not an answer that a run keeps in its own card.</summary>
    string? PermissionTextOf(CanvasItem card) => card.TextContent;

    /// <summary>Runs the card once. It never asks anything and never shows a window; what needs the user is an error.</summary>
    /// <param name="card">The stored card the user allowed: run this one, do not read it again.</param>
    /// <param name="input">
    /// The text of the event, or null. It comes from outside: a runner may pass it on as standard input or as one argument
    /// of its own, and never puts it into a command line, a script or an address as written. A runner may ignore it.
    /// </param>
    Task<CardRunResult> RunAsync(CanvasItem card, string? input, CancellationToken ct = default);
}

/// <summary>Something Idrak reported, already without anything a prompt, an answer or an error message could hold.</summary>
public sealed record ModelEvent(EventKind Kind, string Title);

/// <summary>What the AI library reports. Nothing is subscribed while nobody listens.</summary>
public interface IModelEventSource
{
    /// <summary>Calls <paramref name="seen"/> on a thread of its own, never on the thread of a model, until it is disposed.</summary>
    IDisposable Listen(IReadOnlySet<EventKind> kinds, Action<ModelEvent> seen);
}

/// <summary>The time parts the app already has: the one scheduler of its timers and reminders.</summary>
public interface ITimeSignals
{
    /// <summary>Calls <paramref name="tick"/> about once a minute until it is disposed.</summary>
    IDisposable EveryMinute(Action tick);

    /// <summary>Calls <paramref name="due"/> when a timer ended or a reminder fell due, until it is disposed.</summary>
    IDisposable Alerts(Action<ScheduledAlert> due);
}

/// <summary>What a hook needs from the window.</summary>
public interface IAutomationWindow
{
    /// <summary>Saves what is being typed in the card, when its pad is open, so that a hook adds to it and does not replace it.</summary>
    Task CommitEditsAsync(Guid padId, Guid cardId);

    void Notify(string title, string text, Guid padId, Guid cardId);

    /// <summary>Whether the user allows changes on this Repository card; null when its pad is not open here.</summary>
    Task<RepositoryControlSwitch?> ChangesOfAsync(Guid padId, Guid cardId) => Task.FromResult<RepositoryControlSwitch?>(null);
}

/// <summary>The hooks that are at work on this flow. A change recorded inside belongs to them.</summary>
public static class HookChain
{
    private static readonly AsyncLocal<IReadOnlyList<Guid>?> s_current = new();

    public static IReadOnlyList<Guid> Current => s_current.Value ?? [];

    /// <summary>True while a hook does its work here.</summary>
    public static bool IsHook => s_current.Value is { Count: > 0 };

    internal static async Task<T> RunAsync<T>(IReadOnlyList<Guid> chain, Func<Task<T>> work)
    {
        s_current.Value = chain; // an async method gives its caller the old value back
        return await work().ConfigureAwait(false);
    }
}
