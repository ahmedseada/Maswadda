using System.Globalization;
using Maswadda.Application.Deploy;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

public enum DeployIisKind
{
    Heading,
    Site,
    Application,
    Pool
}

/// <summary>What one line of the IIS view says.</summary>
/// <param name="Name">Of an application its path; "/" for the website itself.</param>
/// <param name="Label">What the line shows as its name.</param>
/// <param name="Site">The website of an application.</param>
/// <param name="Problem">Why it can't answer; empty when nothing is wrong.</param>
/// <param name="Word">The state in a word, or the problem in two.</param>
/// <param name="Count">Of a heading the lines under it, of a pool the applications in it.</param>
/// <param name="CanFold">Something is under it that can be hidden.</param>
internal sealed record DeployIisLine(DeployIisKind Kind, string Name, string Label, string Detail = "", IisRunState State = IisRunState.Unknown, bool IsOurs = true, string Site = "", string Pool = "",
    string Folder = "", string Problem = "", string Word = "", int Count = 0, bool IsIndented = false, bool CanFold = false, bool IsFolded = false)
{
    /// <summary>The same thing in IIS, however it is.</summary>
    public (DeployIisKind, string, string) Id => (Kind, Site, Name);

    public bool IsUp => State is IisRunState.Started or IisRunState.Starting;
}

/// <summary>Makes the lines from what IIS said: grouped, filtered and searched. It asks nothing, so it is quick with hundreds of websites too.</summary>
/// <param name="folded">Names of headings, and of pools as <see cref="FoldOf"/> gives them.</param>
/// <param name="loginProblem">Why the login of a pool failed when it was last checked; null when it did not.</param>
internal sealed class DeployIisLines(IisPicture picture, DeployIisLook look, string search, IReadOnlySet<string> folded, Func<IisPool, string?> loginProblem)
{
    public const string Sites = "Websites", Pools = "Application pools", Unused = "Not used", Missing = "Pools that are not in IIS", Problems = "Problems", Running = "Running", Stopped = "Stopped";

    private readonly string[] _words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private readonly IisSite[] _sites = [.. picture.Sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    private readonly IisPool[] _sortedPools = [.. picture.Pools.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    private readonly Dictionary<string, IisPool> _pools = picture.Pools.DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
    private readonly ILookup<string, (IisSite Site, IisApplication Application)> _uses =
        picture.Sites.SelectMany(s => s.Applications.Select(a => (Site: s, Application: a))).ToLookup(u => u.Application.Pool, StringComparer.OrdinalIgnoreCase);

    public static string FoldOf(string pool) => $"pool {pool}";

    public IReadOnlyList<DeployIisLine> Build() => look.By switch
    {
        DeployIisGrouping.Pool => ByPool(),
        DeployIisGrouping.State => ByState(),
        _ =>
        [
            .. look.Show == DeployIisShow.Pools ? [] : Group(Sites, [.. _sites.Select(SiteWithApplications)]),
            .. look.Show == DeployIisShow.Websites ? [] : Group(Pools, [.. _sortedPools.Select(PoolAlone)])
        ]
    };

    /// <summary>A line of its own for an application, or for the website itself with the path "/".</summary>
    public DeployIisLine Of(IisSite site, IisApplication application, bool isUnderPool = false)
    {
        (string problem, string word) = ProblemOf(site, application);
        return new DeployIisLine(DeployIisKind.Application, application.Path, isUnderPool ? NameOf(site.Name, application.Path) : application.Path, isUnderPool ? BindingsOf(site) : application.Pool,
            IsOurs: application.Path == "/" ? site.Ours : application.Ours, Site: site.Name, Pool: application.Pool, Folder: application.Folder, Problem: problem, Word: problem.Length > 0 ? word : string.Empty, IsIndented: true);
    }

    /// <summary>"shop" for the website itself, "shop/api" for an application in it.</summary>
    public static string NameOf(string site, string path) => path == "/" ? site : site + path;

    private DeployIisLine[] ByState()
    {
        (string Heading, IReadOnlyList<DeployIisLine> Lines)[] all =
        [
            .. look.Show == DeployIisShow.Pools ? [] : _sites.Select(SiteWithApplications).Where(l => l.Count > 0).Select(l => (HeadingOf(l), Named(l, "Website"))),
            .. look.Show == DeployIisShow.Websites ? [] : _sortedPools.Select(PoolAlone).Where(l => l.Count > 0).Select(l => (HeadingOf(l), Named(l, "Pool")))
        ];
        return [.. new[] { Problems, Running, Stopped }.SelectMany(h => all.Where(l => l.Heading == h).Select(l => l.Lines).ToArray() is { Length: > 0 } lines ? Group(h, lines) : [])];

        static string HeadingOf(IReadOnlyList<DeployIisLine> lines) => lines.Any(l => l.Problem.Length > 0) ? Problems : lines[0].IsUp ? Running : Stopped;

        // Here a website and its pool stand in one list and often have the same name.
        static IReadOnlyList<DeployIisLine> Named(IReadOnlyList<DeployIisLine> lines, string kind) => [lines[0] with { Detail = $"{kind}  {lines[0].Detail}".TrimEnd() }, .. lines.Skip(1)];
    }

    private DeployIisLine[] ByPool()
    {
        IReadOnlyList<DeployIisLine>[] used = [.. _sortedPools.Where(p => _uses[p.Name].Any()).Select(PoolWithApplications)];
        IReadOnlyList<DeployIisLine>[] unused = look.Show == DeployIisShow.Websites ? [] : [.. _sortedPools.Where(p => !_uses[p.Name].Any()).Select(PoolAlone)];
        IReadOnlyList<DeployIisLine>[] missing = look.Show == DeployIisShow.Pools ? [] : [.. _uses.Where(u => !_pools.ContainsKey(u.Key)).SelectMany(ApplicationsOf).Select(l => (IReadOnlyList<DeployIisLine>)[l])];
        return [.. missing.Length > 0 ? Group(Missing, missing) : [], .. Group(Pools, used), .. unused.Any(u => u.Count > 0) ? Group(Unused, unused) : []];
    }

    /// <summary>A heading with its count. One that has nothing under it is there only while nothing is searched or filtered.</summary>
    private DeployIisLine[] Group(string name, IReadOnlyList<IReadOnlyList<DeployIisLine>> parts)
    {
        int count = parts.Count(p => p.Count > 0);
        bool isFolded = IsFolded(name);
        return count == 0 && (_words.Length > 0 || look.IsFiltered) ? []
            : [new DeployIisLine(DeployIisKind.Heading, name, name, Count: count, CanFold: true, IsFolded: isFolded), .. isFolded ? [] : parts.SelectMany(p => p)];
    }

    /// <summary>A search shows what it finds, wherever it is.</summary>
    private bool IsFolded(string name) => _words.Length == 0 && folded.Contains(name);

    /// <summary>The website and what is in it. Something in it that fits brings the website along.</summary>
    private IReadOnlyList<DeployIisLine> SiteWithApplications(IisSite site)
    {
        IisApplication? root = site.Applications.FirstOrDefault(a => a.Path == "/");
        string bindings = BindingsOf(site);
        (string problem, string word) = root is null ? (string.Empty, string.Empty) : ProblemOf(site, root);
        if (site.State == IisRunState.Unknown)
        {
            (problem, word) = ("IIS does not say whether it runs.", "Not known");
        }

        var line = new DeployIisLine(DeployIisKind.Site, site.Name, site.Name, bindings, site.State, site.Ours, Pool: root?.Pool ?? string.Empty, Folder: root?.Folder ?? string.Empty,
            Problem: problem, Word: word.Length > 0 ? word : site.State.ToString());
        bool isFound = Has(site.Name, bindings, IisPlaces.AddressOf(site.Bindings, string.Empty), root?.Folder);
        DeployIisLine[] inside =
        [
            .. site.Applications.Where(a => a.Path != "/").OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).Select(a => Of(site, a))
                .Where(a => Fits(a, site.State) && (isFound || Has(a.Site + a.Name, a.Pool, a.Folder)))
        ];
        return (isFound && Fits(line, site.State)) || inside.Length > 0 ? [line, .. inside] : [];
    }

    private IReadOnlyList<DeployIisLine> PoolAlone(IisPool pool) => Of(pool) is var line && Fits(line, pool.State) && IsFound(pool) ? [line] : [];

    private IReadOnlyList<DeployIisLine> PoolWithApplications(IisPool pool)
    {
        bool isFound = IsFound(pool);
        DeployIisLine[] inside = [.. look.Show == DeployIisShow.Pools ? [] : ApplicationsOf(_uses[pool.Name], isFound)];
        DeployIisLine line = Of(pool) with { CanFold = inside.Length > 0, IsFolded = inside.Length > 0 && IsFolded(FoldOf(pool.Name)) };
        return (isFound && Fits(line, pool.State)) || inside.Length > 0 ? [line, .. line.IsFolded ? [] : inside] : [];
    }

    private IEnumerable<DeployIisLine> ApplicationsOf(IEnumerable<(IisSite Site, IisApplication Application)> uses) => ApplicationsOf(uses, isFound: false);

    private IEnumerable<DeployIisLine> ApplicationsOf(IEnumerable<(IisSite Site, IisApplication Application)> uses, bool isFound) =>
        uses.Select(u => (Line: Of(u.Site, u.Application, isUnderPool: true), u.Site)).OrderBy(u => u.Line.Label, StringComparer.OrdinalIgnoreCase)
            .Where(u => Fits(u.Line, u.Site.State) && (isFound || Has(u.Line.Label, u.Line.Pool, u.Line.Folder, u.Line.Detail))).Select(u => u.Line);

    public DeployIisLine Of(IisPool pool)
    {
        int uses = _uses[pool.Name].Count();
        (string problem, string word) = pool.State == IisRunState.Unknown ? ("IIS does not say whether it runs.", "Not known")
            : loginProblem(pool) is { } login ? ($"Its login fails. {login}", "Login fails")
            : pool.State == IisRunState.Stopped && _uses[pool.Name].Any(u => u.Site.State == IisRunState.Started) ? ("It is stopped, so what runs in it does not answer.", "Stopped")
            : (string.Empty, pool.State.ToString());
        return new DeployIisLine(DeployIisKind.Pool, pool.Name, pool.Name, pool.Identity == IisIdentity.ApplicationPool ? string.Empty : DeployFormViewModel.AccountText(pool), pool.State, pool.Ours, Problem: problem, Word: word, Count: uses);
    }

    /// <summary>A website that runs answers only when the pool of what is asked runs too.</summary>
    private (string Problem, string Word) ProblemOf(IisSite site, IisApplication application) =>
        site.State != IisRunState.Started ? (string.Empty, string.Empty)
        : !_pools.TryGetValue(application.Pool, out IisPool? pool) ? ($"Its application pool {application.Pool} is not in IIS.", "No pool")
        : pool.State == IisRunState.Stopped ? ($"Its application pool {application.Pool} is stopped.", "Pool stopped")
        : (string.Empty, string.Empty);

    private bool IsFound(IisPool pool) => Has(pool.Name, DeployFormViewModel.AccountText(pool));

    private bool Fits(DeployIisLine line, IisRunState state) =>
        (look.From == DeployIisFrom.Any || line.IsOurs == (look.From == DeployIisFrom.Cards)) && look.How switch
        {
            DeployIisHow.Running => state is IisRunState.Started or IisRunState.Starting,
            DeployIisHow.Stopped => state is IisRunState.Stopped or IisRunState.Stopping,
            DeployIisHow.Problems => line.Problem.Length > 0,
            _ => true
        };

    /// <summary>Every word is somewhere in it.</summary>
    private bool Has(params string?[] texts) => _words.All(w => texts.Any(t => t?.Contains(w, StringComparison.OrdinalIgnoreCase) == true));

    private static string BindingsOf(IisSite site) => string.Join(", ", site.Bindings.Select(b => $"{b.HostName}:{b.Port.ToString(CultureInfo.InvariantCulture)}"));
}
