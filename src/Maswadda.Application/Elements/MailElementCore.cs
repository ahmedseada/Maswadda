using Maswadda.Application.Calendar;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Mail card: only which folder it shows. No mail is ever stored.</summary>
public sealed record MailElementData
{
    /// <summary>Outlook's id of the folder; null for the Inbox.</summary>
    public string? FolderId { get; init; }

    public string? StoreId { get; init; }

    public string? FolderName { get; init; }
}

/// <summary>Core of the Mail card. Its texts are empty, so mail can't reach search, copies, exports or AI through it.</summary>
public sealed class MailElementCore : ElementCoreBase<MailElementData>
{
    private const int MaxId = 2_000;
    private const int MaxName = 200;

    public MailElementCore(MailElementData? data = null)
        : base(data ?? new MailElementData())
    {
        SetFolder(Data.FolderId, Data.StoreId, Data.FolderName);
    }

    public static MailElementCore Load(string? stored) => new(LoadData(stored, () => new MailElementData()));

    /// <summary>Chooses a folder; without valid ids it is the Inbox.</summary>
    public void SetFolder(string? folderId, string? storeId, string? name) =>
        Data = IsId(folderId) && IsId(storeId)
            ? new MailElementData { FolderId = folderId, StoreId = storeId, FolderName = OutsideText.Clean(name, MaxName) }
            : new MailElementData();

    public override string ToPlainText() => string.Empty;

    private static bool IsId(string? id) => id is { Length: > 0 and <= MaxId } && id.All(char.IsAsciiHexDigit);
}
