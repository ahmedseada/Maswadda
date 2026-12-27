using Maswadda.Application.Models;

namespace Maswadda.Application.Repositories;

public enum RepositoryService
{
    GitHub = 0,
    AzureDevOps = 1,

    /// <summary>gitlab.com, or the user's own GitLab server.</summary>
    GitLab = 2,

    /// <summary>The chats of Microsoft Teams, for the Teams Chat card. It has no repositories: only its sign-in and its calls go the same way.</summary>
    MicrosoftTeams = 3
}

/// <summary>One server of a service. A sign-in or token belongs to one site and is sent to no other.</summary>
/// <param name="Server">The host as people know it, for example "github.com" or "git.example.com".</param>
public readonly record struct RepositorySite(RepositoryService Service, string Server)
{
    public bool IsOwnServer => Service == RepositoryService.GitLab && Server != GitLabServers.Home;

    public string Name => IsOwnServer ? $"GitLab ({Server})" : RepositoryAddress.NameOf(Service);

    /// <summary>What is saved as the pasted token of this site, encrypted.</summary>
    public string? StoredToken(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Service switch
        {
            RepositoryService.GitHub => settings.GitHubTokenProtected,
            RepositoryService.GitLab => IsOwnServer ? settings.GitLabServerTokenProtected : settings.GitLabTokenProtected,
            RepositoryService.MicrosoftTeams => null, // only a sign-in; no pasted token is ever sent there
            _ => settings.AzureDevOpsTokenProtected
        };
    }

    /// <summary>The service's own site on the internet.</summary>
    public static implicit operator RepositorySite(RepositoryService service) => new(service, service switch
    {
        RepositoryService.GitHub => "github.com",
        RepositoryService.GitLab => GitLabServers.Home,
        RepositoryService.MicrosoftTeams => "graph.microsoft.com",
        _ => "dev.azure.com"
    });
}

/// <summary>
/// A repository on GitHub, GitLab or Azure DevOps Services. Only the names are kept from an address: a user name, password or token
/// inside it is dropped when it is read, so it can't be shown, stored or sent.
/// </summary>
/// <param name="Owner">The GitHub owner, the Azure DevOps organization, or the GitLab group with its subgroups ("group/sub").</param>
/// <param name="Project">The Azure DevOps project; empty for the others.</param>
public sealed record RepositoryAddress(RepositoryService Service, string Owner, string Project, string Name)
{
    private const int MaxLength = 2_000;
    private const string OldAzureHost = ".visualstudio.com";

    /// <summary>The GitLab server; empty for the others, which have one each.</summary>
    public string Server { get; init; } = string.Empty;

    public RepositorySite Site => Service == RepositoryService.GitLab ? new RepositorySite(Service, Server) : Service;

    public string ServiceName => Site.Name;

    /// <summary>What the service calls its things.</summary>
    public RepositoryWords Words => RepositoryWords.For(Service);

    /// <summary>What the card shows, for example "owner/name".</summary>
    public string Label => Project.Length == 0 || Project == Name ? $"{Owner}/{Name}" : $"{Owner}/{Project}/{Name}";

    /// <summary>The repository's page, made from the names only. Every page the card opens starts with it or <see cref="ProjectAddress"/>.</summary>
    public string WebAddress => Service switch
    {
        RepositoryService.GitHub => $"https://github.com/{Escape(Owner)}/{Escape(Name)}",
        RepositoryService.GitLab => $"https://{Server}/{string.Join('/', Owner.Split('/').Select(Escape))}/{Escape(Name)}",
        _ => $"{ProjectAddress}/_git/{Escape(Name)}"
    };

    /// <summary>The Azure DevOps project's page, which holds the work items and builds.</summary>
    public string ProjectAddress => $"https://dev.azure.com/{Escape(Owner)}/{Escape(Project)}";

    public static string NameOf(RepositoryService service) => service switch
    {
        RepositoryService.GitHub => "GitHub",
        RepositoryService.GitLab => "GitLab",
        RepositoryService.MicrosoftTeams => "Microsoft Teams",
        _ => "Azure DevOps"
    };

    /// <summary>
    /// Reads the address that a card has stored. An own GitLab server is taken from it even when the user has not set that
    /// server here: the card then shows its name, and <c>RepositoryApi</c> sends nothing to it.
    /// </summary>
    public static RepositoryAddress? ParseStored(string? text) =>
        Parse(text) ?? (Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) && GitLabServers.HostOf(uri.GetLeftPart(UriPartial.Authority)) is { } server
            && Parse(text, server) is { } own && own.WebAddress == text ? own : null);

    /// <summary>Reads a web, https or ssh address of a repository; null when it is not on one of the services.</summary>
    /// <param name="ownServer">The GitLab server that the user has set. An address on any other server is not taken for GitLab.</param>
    public static RepositoryAddress? Parse(string? text, string? ownServer = null)
    {
        if (Read(text) is not var (host, path))
        {
            return null;
        }

        RepositoryAddress? found = host switch
        {
            "github.com" or "www.github.com" or "ssh.github.com" when path.Length >= 2 => new(RepositoryService.GitHub, path[0], string.Empty, WithoutGit(path[1])),
            "ssh.dev.azure.com" or "vs-ssh.visualstudio.com" when path is ["v3", var owner, var project, var name] => new(RepositoryService.AzureDevOps, owner, project, name),
            GitLabServers.Home or "altssh.gitlab.com" => GitLab(GitLabServers.Home, path),
            _ when host == ownServer => GitLab(host, path),
            _ when AzureParts(host, path) is var (organization, rest) => Azure(organization, rest),
            _ => null
        };
        return found is { Service: RepositoryService.GitLab } ? found : found is not null && IsName(found.Owner) && IsName(found.Name) && (found.Service == RepositoryService.GitHub || IsName(found.Project)) ? found : null;
    }

    /// <summary>
    /// Reads the address of a project, with what follows its name. An Azure DevOps project needs no repository in it. The
    /// projects and boards that GitHub and GitLab have outside of a repository are none.
    /// </summary>
    internal static (RepositoryAddress Project, string[] Pages)? ParseProject(string? text, string? ownServer)
    {
        if (Read(text) is not var (host, path))
        {
            return null;
        }

        if (AzureParts(host, path) is var (organization, rest) && rest is [var project, ..])
        {
            project = project == "_git" && rest.Length > 1 ? rest[1] : project;
            return IsName(organization) && IsName(project) && project[0] != '_' ? (new(RepositoryService.AzureDevOps, organization, project, project), rest[1..]) : null;
        }

        if (Parse(text, ownServer) is not { } found || (found.Service == RepositoryService.GitHub ? found.Owner is "orgs" or "users" : path is ["groups", ..]))
        {
            return null;
        }

        int end = Array.IndexOf(path, "-");
        return (found.Service == RepositoryService.AzureDevOps ? found with { Name = found.Project } : found, end < 0 ? [] : path[(end + 1)..]);
    }

    /// <summary>The host and the parts of the path.</summary>
    private static (string Host, string[] Path)? Read(string? text)
    {
        string address = text?.Trim() ?? string.Empty;
        if (address.Length is 0 or > MaxLength)
        {
            return null;
        }

        if (!address.Contains("://", StringComparison.Ordinal))
        {
            // git's short ssh form is "user@host:path"; anything else is a web address without its start.
            int colon = address.IndexOf(':', StringComparison.Ordinal);
            int slash = address.IndexOf('/', StringComparison.Ordinal);
            address = colon > 0 && (slash < 0 || colon < slash) && address[..colon].Contains('@', StringComparison.Ordinal)
                ? $"ssh://{address[..colon]}/{address[(colon + 1)..].TrimStart('/')}"
                : $"https://{address}";
        }

        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("https" or "http" or "ssh"))
        {
            return null;
        }

        return (uri.IdnHost.ToLowerInvariant(), [.. uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString)]);
    }

    /// <summary>The organization in the new and the old kind of address, with what follows it.</summary>
    private static (string Organization, string[] After)? AzureParts(string host, string[] path)
    {
        (string organization, string[] rest) = host switch
        {
            "dev.azure.com" when path.Length > 1 => (path[0], path[1..]),
            _ when host.EndsWith(OldAzureHost, StringComparison.Ordinal) && host != "vs-ssh.visualstudio.com" => (host[..^OldAzureHost.Length], path),
            _ => (string.Empty, path)
        };
        return organization.Length == 0 ? null : (organization, rest is ["DefaultCollection", ..] ? rest[1..] : rest);
    }

    private static RepositoryAddress? Azure(string owner, string[] path) => path switch
    {
        ["_git", var name, ..] => new(RepositoryService.AzureDevOps, owner, name, name), // a project's first repository has its name
        [var project, "_git", var name, ..] => new(RepositoryService.AzureDevOps, owner, project, name),
        _ => null
    };

    /// <summary>A project's address has all its groups; what follows "-" is one of its pages.</summary>
    private static RepositoryAddress? GitLab(string server, string[] path)
    {
        int end = Array.IndexOf(path, "-");
        path = end < 0 ? path : path[..end];
        if (path.Length < 2)
        {
            return null;
        }

        path[^1] = WithoutGit(path[^1]);
        return path.All(IsName) ? new(RepositoryService.GitLab, string.Join('/', path[..^1]), string.Empty, path[^1]) { Server = server } : null;
    }

    private static string WithoutGit(string name) => name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    // A name becomes one part of an address, so it must not be able to change the rest of it.
    internal static bool IsName(string name) =>
        name.Length is > 0 and <= 200 && name is not ("." or "..") && !name.Any(c => char.IsControl(c) || c is '/' or '\\' or '?' or '#' or '@' or ':' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    private static string Escape(string name) => Uri.EscapeDataString(name);
}
