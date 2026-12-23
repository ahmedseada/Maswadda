using Maswadda.Application.Elements.Conversion;

namespace Maswadda.Application.Elements;

/// <summary>
/// Conversion of Secret: it never converts to anything else and never exposes its value (<see cref="ToContent"/> is
/// <see cref="ElementContent.Sensitive"/>). Text can become a Secret: it is encrypted straight away.
/// </summary>
public sealed partial class SecretElementCore : IConvertibleElementCore<SecretElementCore>
{
    /// <summary>The longest text accepted as a secret value.</summary>
    public const int MaxConvertedValueLength = 4096;

    public static SecretElementCore LoadForConversion(string? stored, ElementConversionContext context) => Load(stored);

    /// <summary>Always sensitive: no label, no value, no blocks.</summary>
    public ElementContent ToContent() => ElementContent.Sensitive;

    /// <summary>
    /// One piece of typed text (a note, a code card or selected text: a line, a paragraph or a code block) becomes the
    /// encrypted value; a "Label: value" line also sets the label. Needs the secret protector.
    /// </summary>
    public static ContentImport<SecretElementCore> FromContent(ElementContent content, ElementConversionContext context)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(context);
        if (content.IsSensitive)
        {
            return ContentImport<SecretElementCore>.Reject(ConversionMessages.SecretRefused);
        }

        if (context.SecretProtector is null)
        {
            return ContentImport<SecretElementCore>.Reject("Encrypted storage for secrets is not available on this machine.");
        }

        if (content.IsEmpty)
        {
            return ContentImport<SecretElementCore>.Reject(ConversionMessages.EmptyRefused);
        }

        if (content.SourceText is null)
        {
            return ContentImport<SecretElementCore>.Reject("Secrets are made from a note or code card, or from selected text.");
        }

        if (!ContentShaping.IsSingleText(content) && content.PlainLines().Count != 1)
        {
            return ContentImport<SecretElementCore>.Reject("Only one value can become a secret: select a single line or use Split.");
        }

        string text = ContentShaping.SingleText(content);
        string label = string.IsNullOrWhiteSpace(content.Title) ? DefaultLabel : content.Title!;
        if (content.Blocks[0] is KeyValueBlock kv)
        {
            label = kv.Key;
            text = kv.Value;
        }
        else if (!text.Contains('\n') && ContentShaping.TrySplitKeyValue(text, out string key, out string value))
        {
            label = key;
            text = value;
        }

        if (text.Length > MaxConvertedValueLength)
        {
            return ContentImport<SecretElementCore>.Reject($"Too long for a secret (over {MaxConvertedValueLength} characters).");
        }

        var core = new SecretElementCore();
        core.SetLabel(label);
        core.SetValue(text, context.SecretProtector);
        var losses = new ConversionLosses();
        losses.Add("The text is encrypted and hidden; it no longer shows in search or AI context.");
        return ContentImport<SecretElementCore>.Accept(core, losses, label);
    }
}
