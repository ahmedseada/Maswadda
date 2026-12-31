using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

internal sealed partial class IisWork
{
    private static readonly TimeSpan Recent = TimeSpan.FromDays(1);
    private static readonly TimeSpan LogAge = TimeSpan.FromDays(14);

    /// <summary>The state of each project: IIS is asked first, and then the project itself.</summary>
    public async Task<IReadOnlyDictionary<Guid, DeployStatus>> StatusAsync(IReadOnlyCollection<Guid> projects, CancellationToken ct)
    {
        IReadOnlyList<InstalledEntry> all = _list.All();
        Guid[] wanted = [.. projects.Distinct()];
        if (!wanted.Any(id => all.Any(e => e.Project.ProjectId == id)))
        {
            return wanted.ToDictionary(id => id, _ => new DeployStatus(DeployState.NotDeployed));
        }

        StoredIis now = iis.Read();
        Made made = _list.Made();
        var recent = new Lazy<IReadOnlyList<WindowsEvent>>(() => events.Read(Recent, 400));
        DeployStatus[] states = await Task.WhenAll(wanted.Select(id =>
            all.FirstOrDefault(e => e.Project.ProjectId == id) is { } entry ? StatusOfAsync(entry, now, made, recent, ct) : Task.FromResult(new DeployStatus(DeployState.NotDeployed)))).ConfigureAwait(false);
        return wanted.Zip(states).ToDictionary(p => p.First, p => p.Second);
    }

    /// <summary>What the project printed and what Windows noted about it, newest last.</summary>
    public IReadOnlyList<DeployLogLine> Log(Guid projectId, int limit)
    {
        limit = Math.Clamp(limit, 1, 5000);
        InstalledEntry entry = Find(projectId);
        string logs = LogsOf(entry);
        OutputFiles.Trim(logs, clock.GetUtcNow());
        IReadOnlyList<OutputFile> files = OutputFiles.In(logs);
        List<DeployLogLine> lines = OutputFiles.Tail(files, limit);
        IReadOnlyList<WindowsEvent> all = events.Read(LogAge, 1500);
        lines.AddRange(OfProject(all, entry, SiteId(entry), files).Select(e => new DeployLogLine(e.At, DeployLogSource.Windows, e.IsError, e.Text)));
        return [.. lines.OrderBy(l => l.At).TakeLast(limit)];
    }

    /// <summary>Only the events that name the project's folder, its application or its pool, or a process that belongs to it.</summary>
    private IEnumerable<WindowsEvent> OfProject(IReadOnlyList<WindowsEvent> all, InstalledEntry entry, long? site, IReadOnlyList<OutputFile> files)
    {
        DeployTarget target = entry.Project.Target;
        string[] folders = [.. FoldersOf(entry).Append(ProjectOf(entry)).Select(f => f + "\\")];
        string path = target.Path == "/" ? string.Empty : target.Path;

        // The module names an app by the number of its website, other parts of IIS by its name.
        string[] names = [$"MACHINE/WEBROOT/APPHOST/{target.Site}{path}", .. site is null ? Array.Empty<string>() : [$"/LM/W3SVC/{site}/ROOT{path}"]];
        HashSet<WindowsEvent> named = [.. all.Where(e => IsAboutPool(e, entry.Project.LivePool) || folders.Any(f => e.Text.Contains(f, StringComparison.OrdinalIgnoreCase)) || names.Any(n => HasWhole(e.Text, n)))];
        foreach (WindowsEvent e in all)
        {
            bool isIts = named.Contains(e)
                || Processes(e).Any(id => files.Any(f => f.Process == id && e.At >= f.Started.AddMinutes(-1) && e.At <= f.Written.AddMinutes(10))
                    || named.Any(n => Processes(n).Contains(id) && (n.Id == 1001 ? e.At >= n.At : (n.At - e.At).Duration() < TimeSpan.FromMinutes(5))));
            if (isIts)
            {
                yield return e;
            }
        }
    }

    private long? SiteId(InstalledEntry entry)
    {
        try
        {
            return iis.Read().Site(entry.Project.Target.Site)?.Id;
        }
        catch (DeployException)
        {
            return null; // without IIS the log is still there
        }
    }

    /// <summary>The processes that the event is about: the one that wrote it, and those that its text names.</summary>
    private static IEnumerable<int> Processes(WindowsEvent e)
    {
        // IIS' own services write about others.
        if (e.ProcessId > 0 && !e.IsOfIis)
        {
            yield return e.ProcessId;
        }

        foreach (Match match in ProcessInText().Matches(e.Text))
        {
            string number = match.Groups["id"].Value;
            if (number.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? int.TryParse(number.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int id) : int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out id))
            {
                yield return id;
            }
        }
    }

    /// <summary>"/shop" is not meant by a text about "/shop/api" or "/shop2".</summary>
    private static bool HasWhole(string text, string name)
    {
        for (int at = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            int end = at + name.Length;
            if (end == text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] is '/' or '-' or '_' or '.' && end + 1 < text.Length && !char.IsWhiteSpace(text[end + 1])))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAboutPool(WindowsEvent e, string pool) => e.IsOfIis && e.Text.Contains($"'{pool}'", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why IIS stopped the pool or could not start it; null when nothing says so.</summary>
    private static string? FailureOf(string pool, IReadOnlyList<WindowsEvent> recent, Made made)
    {
        WindowsEvent[] about = [.. recent.Where(e => IsAboutPool(e, pool) && e.At > made.TouchedAt(pool))];
        if (about.Any(e => e.Id is 5021 or 5022 or 5057))
        {
            return $"The account of the application pool {pool} does not work: its name or password is wrong, or it may not log on as a batch job.";
        }

        return about.Any(e => e.Id is 5002) ? $"IIS stopped the application pool {pool} because its apps crashed again and again. The log says more."
            : about.Any(e => e.Id is 5059) ? $"IIS stopped the application pool {pool} because its process could not be started."
            : null;
    }

    private async Task<DeployStatus> StatusOfAsync(InstalledEntry entry, StoredIis now, Made made, Lazy<IReadOnlyList<WindowsEvent>> recent, CancellationToken ct, ProbeAnswer? known = null)
    {
        DeployTarget target = entry.Project.Target;
        StoredSite? site = now.Site(target.Site);
        StoredApplication? application = site?.At(target.Path);
        if (site is null || application is null)
        {
            return new DeployStatus(DeployState.Missing, site is null ? $"The website {target.Site} is not in IIS any more." : $"There is nothing at {target.Path} in {target.Site} any more.");
        }

        if (Live(entry, now) is not { } live)
        {
            return new DeployStatus(DeployState.Missing, "IIS has another folder at this place now.");
        }

        Uri? address = AddressOf(site, target.Path);
        if (!now.Runs)
        {
            return Say(DeployState.Stopped, "IIS itself is stopped on this computer.");
        }

        StoredPool? pool = now.Pool(application.Pool);
        if (pool is null)
        {
            return Say(DeployState.FailedToStart, $"Its application pool {application.Pool} is not in IIS any more.");
        }

        if (pool.State is IisRunState.Stopped or IisRunState.Stopping)
        {
            return FailureOf(pool.Name, recent.Value, made) is { } why ? Say(DeployState.FailedToStart, why) : Say(DeployState.Stopped, $"The application pool {pool.Name} is stopped.");
        }

        if (site.State is IisRunState.Stopped or IisRunState.Stopping)
        {
            return recent.Value.Any(e => e.IsOfIis && e.Id is 1004 or 1007 && e.Text.Contains($"'{site.Id}'", StringComparison.Ordinal))
                ? Say(DeployState.Stopped, $"The website {site.Name} is stopped: another program may use its port.")
                : Say(DeployState.Stopped, $"The website {site.Name} is stopped.");
        }

        if (address is null)
        {
            return Say(DeployState.Deployed, "The website has no address for a browser.");
        }

        if (!Directory.Exists(application.Folder))
        {
            return Say(DeployState.FailedToStart, "Its files are gone. Deploy it again.");
        }

        ProbeAnswer answer = known ?? await probe.AskAsync(site.Bindings.First(b => b.Protocol == address.Scheme), address, _patience.Status, ct).ConfigureAwait(false);
        if (answer.TimedOut)
        {
            // IIS tries a broken app several times before it answers. Its log knows already.
            answer = EndedAtStart(entry with { Project = entry.Project with { LiveVersion = live } }, clock.GetUtcNow() - TimeSpan.FromMinutes(5)) ?? answer;
        }

        return answer switch
        {
            { Failure: { } failure } => Say(DeployState.FailedToStart, WhyNot(failure, answer.Detail, pool.Name, entry.Project.Kind, recent, made)),
            { Code: > 0 } when entry.Project.Kind == DeployKind.Static && !entry.IsTheirs(live) && RootFileOf(application.Folder, target.Path) is { } file => Say(DeployState.FailedToStart,
                $"It was built for the root of a website and will not find its files under {target.Path}: its page asks for {file}. Build it for {WebConfig.Href(target.Path)}, or give it a website of its own."),
            { Code: > 0 } => Say(DeployState.Running, null),
            { TimedOut: true } => Say(DeployState.Deployed, "It has not answered yet. A first start can take a while."),
            _ => Say(DeployState.FailedToStart, "Nothing answers at its address.")
        };

        DeployStatus Say(DeployState state, string? reason) => new(state, reason, live, address);
    }

    private static string? RootFileOf(string folder, string path)
    {
        try
        {
            return WebConfig.RootFileOf(folder, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>What an error of IIS means. The numbers are those of Microsoft's list for the ASP.NET Core module.</summary>
    private static string WhyNot(string failure, string detail, string pool, DeployKind kind, Lazy<IReadOnlyList<WindowsEvent>> recent, Made made) => failure switch
    {
        ProbeAnswer.Ended => $"The app ended while it started{(detail.Length > 0 ? $" ({detail})" : string.Empty)}. The log says why.",
        "500.19" when detail.Contains("0x80070005", StringComparison.OrdinalIgnoreCase) => "IIS may not read the web.config of this version (error 500.19).",
        "500.19" when detail.Contains("0x80070021", StringComparison.OrdinalIgnoreCase) => "This server does not allow a setting of its web.config: the setting is locked in IIS (error 500.19).",
        "500.19" when SameType().Match(WebUtility.HtmlDecode(detail)) is { Success: true } twice =>
            $"Its web.config adds the file type {twice.Groups["type"].Value}, which this server has already (error 500.19). Put <remove fileExtension=\"{twice.Groups["type"].Value}\" /> before it.",
        "500.19" when detail.Contains("0x800700b7", StringComparison.OrdinalIgnoreCase) => "Its web.config repeats a setting that a web.config above it has already (error 500.19).",
        "500.19" when detail.Contains("0x8007000d", StringComparison.OrdinalIgnoreCase) => kind == DeployKind.AspNetCore
            ? "IIS does not understand its web.config (error 500.19). Usually Microsoft's Hosting Bundle is missing, or was installed before IIS: repair it."
            : "IIS does not understand its web.config (error 500.19). Usually a module is missing that it needs, such as URL Rewrite.",
        "500.19" => "IIS cannot use its web.config (error 500.19).",
        "500.21" => "Microsoft's ASP.NET Core module is not ready in IIS (error 500.21). Install or repair the Hosting Bundle.",
        "500.30" => "The app ended while it started (error 500.30). The log says why.",
        "500.31" => "The version of .NET that the app needs is not on this computer (error 500.31).",
        "500.32" => $"The app was published for another kind of processor than the application pool {pool} runs (error 500.32).",
        "500.33" => "ASP.NET Core of the version that the app needs is not on this computer (error 500.33).",
        "500.34" => $"The application pool {pool} runs .NET apps of two kinds that cannot be together (error 500.34). Give it a pool of its own.",
        "500.35" => $"The application pool {pool} runs a second .NET app in the same process (error 500.35). Give it a pool of its own.",
        "500.36" => "A part of Microsoft's ASP.NET Core module is missing (error 500.36). Repair the Hosting Bundle.",
        "500.37" => "The app took too long to start (error 500.37).",
        "500.38" => "The app was published as one file, and its program was not found in it (error 500.38).",
        "502.5" => "The app's process could not be started, or ended at once (error 502.5). The log says why.",
        "503" => FailureOf(pool, recent.Value, made) ?? $"The application pool {pool} does not run (error 503).",
        _ => $"IIS reports the error {failure}. The log may say more."
    };

    internal static Uri? AddressOf(StoredSite site, string path)
    {
        if ((site.Bindings.FirstOrDefault(b => b.Protocol == "http") ?? site.Bindings.FirstOrDefault(b => b.Protocol == "https")) is not { } binding)
        {
            return null;
        }

        string host = binding.HostName is { Length: > 0 } name && !name.StartsWith('*') ? name
            : binding.Address is "" or "*" or "0.0.0.0" or "::" or "[::]" ? "localhost"
            : binding.Address.Contains(':', StringComparison.Ordinal) ? $"[{binding.Address.Trim('[', ']')}]" : binding.Address;
        return Uri.TryCreate(string.Create(CultureInfo.InvariantCulture, $"{binding.Protocol}://{host}:{binding.Port}{WebConfig.Href(path)}"), UriKind.Absolute, out Uri? address) ? address : null;
    }

    [GeneratedRegex(@"'mimeMap'[^\r\n]*?'fileExtension'[^\r\n]*?'(?<type>\.[^'\s]{1,40})'")]
    private static partial Regex SameType();

    [GeneratedRegex(@"process\s?id(?: was| of)?\W{1,4}(?<id>0x[0-9a-f]+|\d+)|started process '(?<id>\d+)'", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessInText();
}
