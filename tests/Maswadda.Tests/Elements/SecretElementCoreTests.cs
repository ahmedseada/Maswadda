using Maswadda.Application.Elements;
using Maswadda.Infrastructure.Security;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class SecretElementCoreTests
{
    private const string Plain = "ghp_SuperSecretToken_123";

    [Fact]
    public void Dpapi_RoundTripsAndNeverStoresPlainText()
    {
        if (!DpapiSecretProtector.IsSupported)
        {
            return;
        }

        DpapiSecretProtector protector = new();
        string protectedValue = protector.Protect(Plain);

        Assert.NotEqual(Plain, protectedValue);
        Assert.DoesNotContain(Plain, protectedValue, StringComparison.Ordinal);
        Assert.Equal(Plain, protector.Unprotect(protectedValue));
        Assert.NotEqual(protectedValue, protector.Protect(Plain)); // DPAPI salts every call
        Assert.Equal("ünïcödé ✓ سر", protector.Unprotect(protector.Protect("ünïcödé ✓ سر")));
    }

    [Fact]
    public void Dpapi_RejectsTamperedPayload()
    {
        if (!DpapiSecretProtector.IsSupported)
        {
            return;
        }

        DpapiSecretProtector protector = new();
        byte[] bytes = Convert.FromBase64String(protector.Protect(Plain));
        bytes[^5] ^= 0x5A;
        Assert.ThrowsAny<Exception>(() => protector.Unprotect(Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void SavedJson_HoldsOnlyTheEncryptedValue()
    {
        if (!DpapiSecretProtector.IsSupported)
        {
            return;
        }

        DpapiSecretProtector protector = new();
        SecretElementCore core = new();
        core.SetLabel("GitHub token");
        core.SetValue(Plain, protector);
        Assert.True(core.TryReveal(protector, out _));

        string json = core.Save();
        Assert.DoesNotContain(Plain, json, StringComparison.Ordinal);

        SecretElementCore reloaded = SecretElementCore.Load(json);
        Assert.Equal("GitHub token", reloaded.Label);
        Assert.False(reloaded.IsRevealed);
        Assert.True(reloaded.TryGetValue(protector, out string value, out string? error));
        Assert.Null(error);
        Assert.Equal(Plain, value);
        Assert.Equal(DpapiSecretProtector.SchemeName, reloaded.Data.Scheme);
    }

    [Fact]
    public void Reveal_And_Hide_ControlDisplayValue()
    {
        FakeProtector protector = new();
        SecretElementCore core = new();
        core.SetValue(Plain, protector);

        Assert.True(core.HasValue);
        Assert.Equal(SecretElementCore.Mask, core.DisplayValue);
        Assert.True(core.TryReveal(protector, out string? error));
        Assert.Null(error);
        Assert.Equal(Plain, core.DisplayValue);
        Assert.Equal(Plain, core.RevealedValue);

        core.Hide();
        Assert.False(core.IsRevealed);
        Assert.Equal(SecretElementCore.Mask, core.DisplayValue);
    }

    [Fact]
    public void PlainText_IsAlwaysMasked_MarkdownOnlyWhenRevealed()
    {
        FakeProtector protector = new();
        SecretElementCore core = new();
        core.SetLabel("API key");
        core.SetValue(Plain, protector);

        Assert.Equal($"API key: {SecretElementCore.Mask}", core.ToPlainText());
        Assert.Equal($"## Vault\n\n**API key:** `{SecretElementCore.Mask}`", core.ToMarkdown("Vault"));

        core.TryReveal(protector, out _);
        Assert.DoesNotContain(Plain, core.ToPlainText(), StringComparison.Ordinal);
        Assert.Equal($"API key: {Plain}", core.ToPlainText(includeRevealedValue: true));
        Assert.Contains(Plain, core.ToMarkdown("Vault"), StringComparison.Ordinal);
    }

    [Fact]
    public void SetValue_WhileRevealed_UpdatesTheShownValue_EmptyClears()
    {
        FakeProtector protector = new();
        SecretElementCore core = new();
        core.SetValue("one", protector);
        core.TryReveal(protector, out _);
        core.SetValue("two", protector);
        Assert.Equal("two", core.DisplayValue);

        core.SetValue(string.Empty, protector);
        Assert.False(core.HasValue);
        Assert.Null(core.Data.ProtectedValue);
        Assert.Null(core.Data.Scheme);
        Assert.Equal("API: (empty)", new SecretElementCore(new SecretElementData { Label = "API" }).ToPlainText());
    }

    [Fact]
    public void TryReveal_ReportsUndecryptableAndForeignSchemeValues()
    {
        SecretElementCore broken = new(new SecretElementData { ProtectedValue = "not-a-valid-payload", Scheme = FakeProtector.SchemeName });
        Assert.False(broken.TryReveal(new FakeProtector(), out string? error));
        Assert.Contains("cannot be decrypted", error, StringComparison.Ordinal);
        Assert.False(broken.IsRevealed);

        SecretElementCore foreign = new(new SecretElementData { ProtectedValue = "abc", Scheme = "keychain-v9" });
        Assert.False(foreign.TryGetValue(new FakeProtector(), out _, out string? schemeError));
        Assert.Contains("keychain-v9", schemeError, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_IgnoresNonJsonContent_SoTextIsNeverTreatedAsTheValue()
    {
        SecretElementCore core = SecretElementCore.Load("hunter2");
        Assert.False(core.HasValue);
        Assert.Equal(SecretElementCore.DefaultLabel, core.Label);
    }

    [Fact]
    public void Label_And_ClipboardSettings_AreNormalized()
    {
        SecretElementCore core = new();
        core.SetLabel("   ");
        Assert.Equal(SecretElementCore.DefaultLabel, core.Label);

        Assert.Equal(TimeSpan.FromSeconds(30), core.ClipboardClearDelay);
        core.SetClipboardClearSeconds(5000);
        Assert.Equal(SecretElementCore.MaxClipboardClearSeconds, core.Data.ClipboardClearSeconds);
        core.SetClipboardClearSeconds(0);
        Assert.Null(core.ClipboardClearDelay);
    }

    [Theory]
    [InlineData("s3cret", "s3cret", true)]
    [InlineData("something newer", "s3cret", false)]
    [InlineData(null, "s3cret", false)]
    [InlineData("", "", false)]
    public void ShouldClearClipboard_OnlyWhenItStillHoldsTheSecret(string? clipboard, string copied, bool expected) =>
        Assert.Equal(expected, SecretElementCore.ShouldClearClipboard(clipboard, copied));

    private sealed class FakeProtector : ISecretProtector
    {
        public const string SchemeName = "fake-v1";

        public string Scheme => SchemeName;

        public string Protect(string plaintext) => "enc:" + new string(plaintext.Reverse().ToArray());

        public string Unprotect(string protectedValue) =>
            protectedValue.StartsWith("enc:", StringComparison.Ordinal)
                ? new string(protectedValue[4..].Reverse().ToArray())
                : throw new FormatException("bad payload");
    }
}
