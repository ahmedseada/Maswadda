using Maswadda.Application.Calendar;
using Maswadda.Application.Teams;

namespace Maswadda.Application.Elements;

/// <summary>What the card keeps: which chat, and its name. Never a message, a draft, a token or an account.</summary>
public sealed record TeamsChatElementData
{
    public string? ChatId { get; init; }

    public string? Name { get; init; }
}

/// <summary>One Microsoft Teams chat. What can't be a chat's ID counts as none, so that nothing else gets into an address.</summary>
public sealed class TeamsChatElementCore : ElementCoreBase<TeamsChatElementData>
{
    private const int LongestName = 200;

    public TeamsChatElementCore(TeamsChatElementData? data = null)
        : base(data ?? new TeamsChatElementData())
    {
        Set(Data.ChatId, Data.Name);
    }

    public static TeamsChatElementCore Load(string? stored) => new(LoadData(stored, () => new TeamsChatElementData()));

    public bool IsEmpty => Data.ChatId is null;

    public void Set(string? chat, string? name)
    {
        string clean = OutsideText.Clean(name, LongestName);
        Data = TeamsAddress.IsChat(chat) ? new TeamsChatElementData { ChatId = chat, Name = clean.Length == 0 ? null : clean } : new TeamsChatElementData();
    }

    /// <summary>Nothing: who somebody talks to is not for searches, models or exports.</summary>
    public override string ToPlainText() => string.Empty;
}
