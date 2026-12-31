using System.Text.Json.Serialization;

namespace Maswadda.Application.Deploy;

/// <summary>What was published. Values are stored: never renumber.</summary>
public enum DeployKind
{
    /// <summary>An ASP.NET Core app; IIS starts it through Microsoft's ASP.NET Core module.</summary>
    AspNetCore = 0,

    /// <summary>Files that are given out as they are, for example a built Angular app.</summary>
    Static = 1
}

/// <summary>One published result, kept in the card's folder. <see cref="Id"/> is also the name of its folder.</summary>
/// <param name="Environment">The npm environment or .NET configuration it was published with; empty when there was no choice.</param>
/// <param name="Bytes">Of the files themselves, also when they are packed.</param>
/// <param name="Packed">The files are one zip file, in an exported card. Null when the folder has them as they are.</param>
public sealed record DeployVersion(string Id, DateTimeOffset PublishedAt, string Environment, long Bytes, int Files,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PackedFiles? Packed = null)
{
    /// <summary>What it takes on the disk of the card.</summary>
    [JsonIgnore]
    public long StoredBytes => Packed?.Bytes ?? Bytes;

    /// <summary>Where its files are, when this is its folder: the folder itself, or the zip file in it.</summary>
    public string FilesIn(string folder) => Packed is null ? folder : Path.Combine(folder, VersionZip.FileName);
}

/// <param name="Hash">Of the names, dates and content of all files.</param>
/// <param name="Bytes">Of the zip file.</param>
public sealed record PackedFiles(string Hash, long Bytes);

/// <summary>Where a project goes in IIS. The path is that of an application in the site: "/" for the site itself, or "/shop/api".</summary>
/// <param name="Site">The name of the website: a new one, "Default Web Site", or any other.</param>
/// <param name="Port">For a new website only.</param>
/// <param name="HostName">For a new website only; empty for every name.</param>
/// <param name="Pool">The application pool; several projects may name the same one.</param>
public sealed record DeployTarget(string Site, string Path, int Port, string HostName, string Pool);

/// <summary>A project of a Deploy card.</summary>
public sealed record DeployProject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public DeployKind Kind { get; init; }

    /// <summary>The project's folder or file on the PC that publishes; empty for a folder that was added already published. It is never exported.</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>The npm environment or .NET configuration that Publish uses.</summary>
    public string Environment { get; init; } = string.Empty;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<DeployVersion> Versions { get; init; } = [];

    /// <summary>Null until the user chose where it goes.</summary>
    public DeployTarget? Target { get; init; }

    /// <summary>The project's own publish folder on this PC. Null for that of its list, empty for none. It is never exported.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Folder { get; init; }

    /// <summary>
    /// The very folder that IIS runs it from. Null for the card's <see cref="Elements.DeployElementData.IisFolder"/>, empty for the usual one
    /// although the card has another.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IisFolder { get; init; }

    /// <summary>The <see cref="DeployList"/> it is in.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public Guid List { get; init; }

    public override string ToString() => $"project {Name}";
}

/// <summary>One list of a card's projects, for example Test or Live. A card without any has one that is called Projects.</summary>
/// <param name="PublishFolder">Where a copy of every publish goes on this PC, in a folder for each project; empty for nowhere. It is never exported.</param>
public sealed record DeployList(Guid Id, string Name, string PublishFolder = "");

public enum DeployState
{
    /// <summary>Nothing of it is in IIS.</summary>
    NotDeployed,
    Publishing,
    Deploying,

    /// <summary>It is in IIS; whether it answers is not known yet.</summary>
    Deployed,

    /// <summary>The site and the pool run, and the project answers.</summary>
    Running,

    /// <summary>The site or the pool is stopped.</summary>
    Stopped,
    FailedToStart,

    /// <summary>It was deployed, and somebody removed it from IIS since.</summary>
    Missing
}

/// <param name="Reason">Why it is not running, in words for the user; null when there is nothing to say.</param>
/// <param name="LiveVersion">The <see cref="DeployVersion.Id"/> that IIS runs.</param>
public sealed record DeployStatus(DeployState State, string? Reason = null, string? LiveVersion = null, Uri? Address = null);

/// <summary>A problem to show to the user as it is.</summary>
public sealed class DeployException : Exception
{
    public DeployException(string message)
        : base(message)
    {
    }

    public DeployException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public DeployException()
    {
    }
}
