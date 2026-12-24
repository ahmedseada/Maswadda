namespace Maswadda.Application.Elements;

/// <summary>The address of a card: <c>maswadda://board/{pad id}/card/{card id}</c>.</summary>
public static class CardLink
{
    private const string Scheme = "maswadda://board/";

    public static string To(Guid boardId, Guid cardId) => $"{Scheme}{boardId:D}/card/{cardId:D}";

    public static bool TryParse(string? url, out Guid boardId, out Guid cardId)
    {
        boardId = cardId = Guid.Empty;
        return url is not null
            && url.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            && url[Scheme.Length..].Split('/') is [string board, string card, string id]
            && card.Equals("card", StringComparison.OrdinalIgnoreCase)
            && Guid.TryParse(board, out boardId)
            && Guid.TryParse(id, out cardId);
    }
}
