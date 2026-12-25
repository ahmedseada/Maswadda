namespace Maswadda.Application.Repositories;

public enum RepositoryService
{
    GitHub = 0,
    AzureDevOps = 1
}

/// <summary>
/// A repository on GitHub or Azure DevOps Services. Only the names are kept from an address: a user name, password or token
/// inside it is dropped when it is read, so it can't be shown, stored or sent.
/// </summary>
/// <param name="Owner">The GitHub owner, or the Azure DevOps organization.</param>
/// <param name="Project">The Azure DevOps project; empty for GitHub.</param>
public sealed record RepositoryAddress(RepositoryService Service, string Owner, string Project, string Name)
{
    private const int MaxLength = 2_000;
    private const string OldAzureHost = ".visualstudio.com";

    public string ServiceName => NameOf(Service);

    /// <summary>What the card shows, for example "owner/name".</summary>
    public string Label => Project.Length == 0 || Project == Name ? $"{Owner}/{Name}" : $"{Owner}/{Project}/{Name}";

    /// <summary>The repository's page, made from the names only. Every page the card opens starts with it or <see cref="ProjectAddress"/>.</summary>
    public string WebAddress => Service == RepositoryService.GitHub
        ? $"https://github.com/{Escape(Owner)}/{Escape(Name)}"
        : $"{ProjectAddress}/_git/{Escape(Name)}";

    /// <summary>The Azure DevOps project's page, which holds the work items and builds.</summary>
    public string ProjectAddress => $"https://dev.azure.com/{Escape(Owner)}/{Escape(Project)}";

    public static string NameOf(RepositoryService service) => service == RepositoryService.GitHub ? "GitHub" : "Azure DevOps";

    /// <summary>Reads a web, https or ssh address of a repository; null when it is not one of the two services.</summary>
    public static RepositoryAddress? Parse(string? text)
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

        string[] path = [.. uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString)];
        string host = uri.Host.ToLowerInvariant();
        RepositoryAddress? found = host switch
        {
            "github.com" or "www.github.com" or "ssh.github.com" when path.Length >= 2 => new(RepositoryService.GitHub, path[0], string.Empty, WithoutGit(path[1])),
            "ssh.dev.azure.com" or "vs-ssh.visualstudio.com" when path is ["v3", var owner, var project, var name] => new(RepositoryService.AzureDevOps, owner, project, name),
            "dev.azure.com" when path.Length > 1 => Azure(path[0], path[1..]),
            _ when host.EndsWith(OldAzureHost, StringComparison.Ordinal) && host != "vs-ssh.visualstudio.com" => Azure(host[..^OldAzureHost.Length], path),
            _ => null
        };
        return found is not null && IsName(found.Owner) && IsName(found.Name) && (found.Service == RepositoryService.GitHub || IsName(found.Project)) ? found : null;
    }

    private static RepositoryAddress? Azure(string owner, string[] path)
    {
        if (path is ["DefaultCollection", ..])
        {
            path = path[1..];
        }

        return path switch
        {
            ["_git", var name, ..] => new(RepositoryService.AzureDevOps, owner, name, name), // a project's first repository has its name
            [var project, "_git", var name, ..] => new(RepositoryService.AzureDevOps, owner, project, name),
            _ => null
        };
    }

    private static string WithoutGit(string name) => name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    // A name becomes one part of an address, so it must not be able to change the rest of it.
    private static bool IsName(string name) =>
        name.Length is > 0 and <= 200 && name is not ("." or "..") && !name.Any(c => char.IsControl(c) || c is '/' or '\\' or '?' or '#' or '@' or ':' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);

    private static string Escape(string name) => Uri.EscapeDataString(name);
}
