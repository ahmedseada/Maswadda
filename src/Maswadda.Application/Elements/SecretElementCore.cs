namespace Maswadda.Application.Elements;

/// <summary>Persisted data of a Secret element. The value is only ever stored encrypted.</summary>
public sealed record SecretElementData
{
    public string Label { get; init; } = SecretElementCore.DefaultLabel;

    /// <summary>Base64 payload from <see cref="ISecretProtector.Protect"/>; null when no value has been set.</summary>
    public string? ProtectedValue { get; init; }

    /// <summary>The <see cref="ISecretProtector.Scheme"/> that produced <see cref="ProtectedValue"/>.</summary>
    public string? Scheme { get; init; }

    /// <summary>Seconds after a copy before the clipboard is cleared (only if it still holds the secret); 0 disables it.</summary>
    public int ClipboardClearSeconds { get; init; } = SecretElementCore.DefaultClipboardClearSeconds;
}

/// <summary>
/// Secret element core: a label plus a value that is encrypted at rest, masked by default, revealed on demand and
/// never included in search or AI text (<see cref="ToPlainText()"/> is always masked).
/// </summary>
public sealed partial class SecretElementCore : ElementCoreBase<SecretElementData>
{
    public const string DefaultLabel = "Secret";
    public const string Mask = "••••••••";
    public const int DefaultClipboardClearSeconds = 30;
    public const int MaxClipboardClearSeconds = 600;

    private string? _revealedValue;

    public SecretElementCore(SecretElementData? data = null)
        : base(data ?? new SecretElementData())
    {
    }

    /// <summary>Loads stored content. Non-JSON content is ignored so stray text is never mistaken for a value.</summary>
    public static SecretElementCore Load(string? stored) => new(LoadData(stored, () => new SecretElementData()));

    public string Label => Data.Label;

    public bool HasValue => !string.IsNullOrEmpty(Data.ProtectedValue);

    public bool IsRevealed => _revealedValue is not null;

    /// <summary>The decrypted value while revealed; null otherwise. Never persisted.</summary>
    public string? RevealedValue => _revealedValue;

    /// <summary>What the card shows: the value while revealed, otherwise a fixed-length mask that does not leak the length.</summary>
    public string DisplayValue => _revealedValue ?? (HasValue ? Mask : string.Empty);

    public TimeSpan? ClipboardClearDelay =>
        Data.ClipboardClearSeconds > 0 ? TimeSpan.FromSeconds(Data.ClipboardClearSeconds) : null;

    public void SetLabel(string? label) =>
        Data = Data with { Label = string.IsNullOrWhiteSpace(label) ? DefaultLabel : label.Trim() };

    public void SetClipboardClearSeconds(int seconds) =>
        Data = Data with { ClipboardClearSeconds = Math.Clamp(seconds, 0, MaxClipboardClearSeconds) };

    /// <summary>Encrypts and stores a new value. An empty value clears the secret.</summary>
    public void SetValue(string? plaintext, ISecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        if (string.IsNullOrEmpty(plaintext))
        {
            Data = Data with { ProtectedValue = null, Scheme = null };
            _revealedValue = IsRevealed ? string.Empty : null;
            return;
        }

        Data = Data with { ProtectedValue = protector.Protect(plaintext), Scheme = protector.Scheme };
        if (IsRevealed)
        {
            _revealedValue = plaintext;
        }
    }

    /// <summary>Decrypts the value for display. Returns false with a user-facing message when it cannot be decrypted.</summary>
    public bool TryReveal(ISecretProtector protector, out string? error)
    {
        if (TryGetValue(protector, out string value, out error))
        {
            _revealedValue = value;
            return true;
        }

        return false;
    }

    /// <summary>Masks the value again and forgets the decrypted copy.</summary>
    public void Hide() => _revealedValue = null;

    /// <summary>Decrypts the value without changing the reveal state (used by the copy button).</summary>
    public bool TryGetValue(ISecretProtector protector, out string value, out string? error)
    {
        ArgumentNullException.ThrowIfNull(protector);
        value = string.Empty;
        error = null;
        if (!HasValue)
        {
            return true;
        }

        if (!string.IsNullOrEmpty(Data.Scheme) && !string.Equals(Data.Scheme, protector.Scheme, StringComparison.Ordinal))
        {
            error = $"This secret was protected with '{Data.Scheme}', which is not available here.";
            return false;
        }

        try
        {
            value = protector.Unprotect(Data.ProtectedValue!);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = "This secret cannot be decrypted. It was probably saved by another Windows account or on another PC.";
            return false;
        }
    }

    /// <summary>True when the clipboard still holds the copied secret, so clearing it will not destroy something newer.</summary>
    public static bool ShouldClearClipboard(string? currentClipboardText, string? copiedValue) =>
        !string.IsNullOrEmpty(copiedValue) && string.Equals(currentClipboardText, copiedValue, StringComparison.Ordinal);

    /// <summary>Always masked: this text feeds search and AI context.</summary>
    public override string ToPlainText() => ToPlainText(includeRevealedValue: false);

    /// <summary>"Label: value" with the value only when <paramref name="includeRevealedValue"/> is set and the secret is revealed.</summary>
    public string ToPlainText(bool includeRevealedValue) => $"{Label}: {FormatValue(includeRevealedValue)}";

    /// <summary>Masked unless the user has revealed the value.</summary>
    public override string ToMarkdown(string title) =>
        MarkdownBlocks.Heading(title) +
        $"**{MarkdownBlocks.EscapeInline(Label)}:** {MarkdownBlocks.InlineCode(FormatValue(includeRevealedValue: true))}";

    private string FormatValue(bool includeRevealedValue)
    {
        if (includeRevealedValue && _revealedValue is not null)
        {
            return _revealedValue;
        }

        return HasValue ? Mask : "(empty)";
    }
}
