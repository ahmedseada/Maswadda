using System.Globalization;
using System.Text.Json.Serialization;
using Maswadda.Application.TestServers;

namespace Maswadda.Application.Elements;

/// <summary>
/// Stored data of a Test Server card. Never a password, a certificate or anything the server said. Of ports only the two that the user
/// wrote. That the box may reach one, or that the network may open the site, is not in here but in <see cref="TestServerSwitches"/>.
/// </summary>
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

    /// <summary>The port of the address, with HTTPS on the next one; null for any free one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Port { get; init; }

    /// <summary>The port of this PC that the user wrote for the box. It says nothing about whether the box may reach it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReachPort { get; init; }
}

/// <summary>
/// Which folder and under which name. The text can come from another person, an agent or a file, so a folder is only a full path on
/// a drive of this computer, and a name only what can be a part of a host name.
/// </summary>
public sealed class TestServerElementCore : ElementCoreBase<TestServerElementData>
{
    public const string DefaultName = "site";

    /// <summary>One less than there are, for the one of HTTPS.</summary>
    public const int HighestPort = 65_534;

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
            Port = data.Port is >= 1 and <= HighestPort ? data.Port : null,
            ReachPort = data.ReachPort is >= 1 and <= HighestPort ? data.ReachPort : null,
            Certificate = Enum.IsDefined(data.Certificate) ? data.Certificate : TestCertificateKind.Valid
        };
    }

    public static bool IsName(string? name) =>
        name is { Length: >= 1 and <= LongestName } && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') && name[0] != '-' && name[^1] != '-';

    /// <summary>Null when it is no port.</summary>
    public static int? PortFrom(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is >= 1 and <= HighestPort ? port : null;

    /// <summary>
    /// The port in the box that leads to the one of the PC. Always the same for a card, because the user writes it into the settings of the
    /// app. It can't be the PC's own number: the box shares the ports of the PC, so it would take the visitors of that service.
    /// </summary>
    public static int PortInBox(Guid card) => 48_000 + (int)((uint)card.GetHashCode() % 1_000);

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
