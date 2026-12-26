using System.Runtime.CompilerServices;
using Maswadda.Application.Ports;

namespace Maswadda.Application.CardGraph;

/// <summary>
/// Storage answers on another thread, so two changes of one card could cross: both read it, then the second write takes the
/// first one back. Everything that reads a card, changes it and saves it goes through here, one after another in the order it
/// was asked for, and so does Undo.
/// </summary>
public static class CardWrites
{
    private static readonly ConditionalWeakTable<ICanvasItemRepository, SemaphoreSlim> s_gates = [];
    private static readonly AsyncLocal<Turn?> s_turn = new();

    /// <summary>Runs <paramref name="work"/> on the caller's context. Work inside work runs at once, as part of it.</summary>
    public static async Task<T> OneByOneAsync<T>(ICanvasItemRepository items, Func<Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);
        SemaphoreSlim gate = s_gates.GetValue(items, static _ => new SemaphoreSlim(1, 1));
        if (s_turn.Value is { IsOver: false } outer && outer.Gate == gate)
        {
            return await work();
        }

        await gate.WaitAsync(ct);
        var turn = new Turn(gate);
        s_turn.Value = turn;
        try
        {
            return await work();
        }
        finally
        {
            turn.IsOver = true; // work that was started inside and goes on must wait like everybody else
            gate.Release();
        }
    }

    /// <summary><see cref="OneByOneAsync{T}"/> for work without a result.</summary>
    public static Task OneByOneAsync(ICanvasItemRepository items, Func<Task> work, CancellationToken ct = default) =>
        OneByOneAsync(items, async () =>
        {
            await work();
            return true;
        }, ct);

    private sealed class Turn(SemaphoreSlim gate)
    {
        public SemaphoreSlim Gate => gate;

        public volatile bool IsOver;
    }
}
