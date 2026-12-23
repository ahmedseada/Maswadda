using System.Text.Json;

namespace Maswadda.Application.Elements;

/// <summary>
/// Default implementation shared by element cores: owns the element's data record, saves it through
/// <see cref="ElementJson"/> and loads it tolerantly (empty, broken or legacy plain-text content never throws).
/// </summary>
/// <typeparam name="TData">The element's persisted data shape (stored as JSON in <c>CanvasItem.TextContent</c>).</typeparam>
public abstract class ElementCoreBase<TData> : IPersistedElementCore
    where TData : class
{
    protected ElementCoreBase(TData data)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
    }

    /// <summary>The current data; every mutation replaces or edits it so <see cref="Save"/> always reflects the latest state.</summary>
    public TData Data { get; protected set; }

    /// <summary>Serializes <see cref="Data"/> for <c>CanvasItem.TextContent</c>.</summary>
    public virtual string Save() => ElementJson.Serialize(Data);

    /// <inheritdoc />
    public abstract string ToPlainText();

    /// <inheritdoc />
    /// <remarks>Default: the title as a heading followed by the plain text. Elements override for richer Markdown.</remarks>
    public virtual string ToMarkdown(string title) => MarkdownBlocks.Heading(title) + ToPlainText();

    /// <summary>
    /// Reads stored content: JSON objects are deserialized, anything else is handed to <paramref name="fromLegacyText"/>
    /// (for content written before the element existed, e.g. a migrated SectionHeader's text), and failures fall back to
    /// <paramref name="createDefault"/>.
    /// </summary>
    protected static TData LoadData(string? stored, Func<TData> createDefault, Func<string, TData?>? fromLegacyText = null)
    {
        ArgumentNullException.ThrowIfNull(createDefault);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return createDefault();
        }

        if (stored.TrimStart().StartsWith('{'))
        {
            try
            {
                TData? parsed = ElementJson.Deserialize<TData>(stored);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
            catch (JsonException)
            {
                // Corrupt JSON: fall through to the legacy/default path rather than crash the board load.
            }
            catch (NotSupportedException)
            {
                // Unexpected shape: same fallback.
            }
        }

        return fromLegacyText?.Invoke(stored) ?? createDefault();
    }
}
