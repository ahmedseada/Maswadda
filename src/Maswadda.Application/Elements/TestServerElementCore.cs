using Maswadda.Application.TestServers;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of a Test Server card. Never a password, a certificate, a port or anything the server said.</summary>
public sealed record TestServerElementData
{
    /// <summary>The published folder. It is only read, and only after a click on Start.</summary>
    public string? Folder { get; init; }

    /// <summary>The first part of <c>name.localhost</c>.</summary>
    public string? Name { get; init; }

    public bool Https { get; init; }

    /// <summary>HTTP is sent on to HTTPS.</summary>
    public bool RedirectToHttps { get; init; }

    public TestCertificateKind Certificate { get; init; }
}

/// <summary>
/// Which folder and under which name. The text can come from another person, an agent or a file, so a folder is only a full path on
/// a drive of this computer, and a name only what can be a part of a host name.
/// </summary>
public sealed class TestServerElementCore : ElementCoreBase<TestServerElementData>
{
    public const string DefaultName = "site";

    private const int LongestName = 63;

    public TestServerElementCore(TestServerElementData? data = null)
        : base(data ?? new TestServerElementData())
    {
        Set(Data);
    }

    public static TestServerElementCore Load(string? stored) => new(LoadData(stored, () => new TestServerElementData()));

    public bool IsEmpty => Data.Folder is null;

    public string Name => Data.Name ?? DefaultName;

    /// <summary>What can't be a folder or a name counts as none.</summary>
    public void Set(TestServerElementData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = data with
        {
            Folder = TerminalElementCore.IsFolder(data.Folder) ? data.Folder : null,
            Name = IsName(data.Name) ? data.Name : null,
            Certificate = Enum.IsDefined(data.Certificate) ? data.Certificate : TestCertificateKind.Valid
        };
    }

    public static bool IsName(string? name) =>
        name is { Length: >= 1 and <= LongestName } && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') && name[0] != '-' && name[^1] != '-';

    /// <summary>"My Shop" and "MyShop.Web" as my-shop and myshop-web; null when nothing of it can be in a host name.</summary>
    public static string? NameFrom(string? text)
    {
        string name = string.Join('-', new string([.. (text ?? string.Empty).ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        name = (name.Length > LongestName ? name[..LongestName] : name).Trim('-');
        return IsName(name) ? name : null;
    }

    /// <summary>Nothing: the folder is not for searches, models or exports.</summary>
    public override string ToPlainText() => string.Empty;
}
