namespace Maswadda.Application.Elements;

/// <summary>What a Link card shows.</summary>
public enum LinkView
{
    /// <summary>The page itself, in the card.</summary>
    Page = 0,

    /// <summary>The page's text, tables and pictures in order, in the card's own look.</summary>
    Reader = 1,

    /// <summary>The page's title, description and picture.</summary>
    Summary = 2
}

/// <summary>A Link card's own choice, kept in its metadata. A card without one shows the page.</summary>
public static class LinkViews
{
    public const string MetadataName = "linkView";

    /// <summary>The flag of cards saved before there were three views; on means Page.</summary>
    public const string OldLivePageFlag = "linkLivePage";

    public static LinkView Of(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return !metadata.GetFlag(OldLivePageFlag) && Parse(metadata.GetText(MetadataName)) is { } view ? view : LinkView.Page;
    }

    public static CardMetadata With(CardMetadata metadata, LinkView view)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return metadata.WithFlag(OldLivePageFlag, false).WithText(MetadataName, view.ToString().ToLowerInvariant());
    }

    public static LinkView? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "page" => LinkView.Page,
        "reader" => LinkView.Reader,
        "summary" => LinkView.Summary,
        _ => null
    };
}
