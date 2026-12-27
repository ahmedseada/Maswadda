using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;

namespace Maswadda.Tests.PadAgent;

/// <summary>Made-up pads with cards named c1, c2 and so on.</summary>
internal static class MadePad
{
    public static Guid Id(string card) => new(int.Parse(card[1..], System.Globalization.CultureInfo.InvariantCulture), 0, 0, new byte[8]);

    public static AgentCard Card(string id, string type, string title, string text)
    {
        int number = int.Parse(id[1..], System.Globalization.CultureInfo.InvariantCulture);
        return new AgentCard(Id(id), number, type, title, text, (number - 1) % 4 * 300, (number - 1) / 4 * 300, 260, 260);
    }

    public static AgentPad Of(params AgentCard[] cards) => new([.. cards], [], cards.Max(c => c.Number) + 1);

    /// <summary>The pad as it is in the app: among the user's other pads, in the light look, on Sunday 27 December 2026 at 10:00.</summary>
    public static AgentPad InApp(this AgentPad pad, params AgentPadName[] pads) =>
        pad with { Id = pads[0].Id, Pads = pads, Theme = "light", Now = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Unspecified) };

    public static AgentCard Get(this AgentPad pad, string card) => pad.Find(Id(card))!;
}

/// <summary>A pad in memory and a user who says yes to every change, or no to every one.</summary>
internal sealed class MadeDesk(AgentPad pad, bool accept) : IPadAgentDesk
{
    private AgentChange? _accepted;

    public AgentPad Pad { get; set; } = pad;

    /// <summary>The changes the user was asked about.</summary>
    public List<AgentChange> Proposed { get; } = [];

    /// <summary>Changes made without a yes: must stay empty.</summary>
    public List<AgentChange> Unasked { get; } = [];

    /// <summary>The request ended because the model asked again for a refused change.</summary>
    public bool AskedAgain { get; set; }

    public List<string> Stages { get; } = [];

    /// <summary>Told of every stage as it comes; null when one is over.</summary>
    public Action<string?>? Staged { get; set; }

    /// <summary>Runs after a change was made.</summary>
    public Action? Changed { get; set; }

    public Task<AgentPad> ReadAsync(CancellationToken ct) => Task.FromResult(Pad);

    public Task<bool> AskAsync(AgentChange change, CancellationToken ct)
    {
        Proposed.Add(change);
        _accepted = accept ? change : null;
        return Task.FromResult(accept);
    }

    public Task<string?> ApplyAsync(AgentChange change, CancellationToken ct)
    {
        if (_accepted != change)
        {
            Unasked.Add(change);
        }

        _accepted = null;
        Pad = change.After;
        Changed?.Invoke();
        return Task.FromResult<string?>(null);
    }

    public void Report(string? stage)
    {
        Staged?.Invoke(stage);
        if (stage is not null)
        {
            Stages.Add(stage);
        }
    }
}
