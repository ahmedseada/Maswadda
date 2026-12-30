using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <param name="Folder">As IIS has it, with variables such as %SystemDrive% filled in.</param>
internal sealed record StoredApplication(string Path, string Pool, string Folder);

internal sealed record StoredSite(string Name, long Id, IisRunState State, IReadOnlyList<IisBinding> Bindings, IReadOnlyList<StoredApplication> Applications)
{
    public StoredApplication? At(string path) => Applications.FirstOrDefault(a => Names.Same(a.Path, path));
}

internal sealed record StoredPool(string Name, IisRunState State, IisIdentity Identity, string UserName);

/// <param name="Runs">The service of IIS runs.</param>
/// <param name="HasAspNetCore">IIS knows Microsoft's module for ASP.NET Core.</param>
/// <param name="HasRewrite">IIS knows the URL Rewrite module, so its settings may be written.</param>
internal sealed record StoredIis(IReadOnlyList<StoredSite> Sites, IReadOnlyList<StoredPool> Pools, bool Runs = true, bool HasAspNetCore = true, bool HasRewrite = false)
{
    public StoredSite? Site(string name) => Sites.FirstOrDefault(s => Names.Same(s.Name, name));

    public StoredPool? Pool(string name) => Pools.FirstOrDefault(p => Names.Same(p.Name, name));

    public IEnumerable<(StoredSite Site, StoredApplication Application)> InPool(string pool) =>
        Sites.SelectMany(s => s.Applications.Where(a => Names.Same(a.Pool, pool)).Select(a => (s, a)));
}

/// <summary>
/// IIS itself, in small steps that each happen as a whole or not at all. The rules are in <see cref="IisWork"/>.
/// A problem is a <see cref="DeployException"/> in words for the user.
/// </summary>
internal interface IIisStore
{
    StoredIis Read();

    void CreatePool(string name, IisAccount account);

    void SetAccount(string pool, IisAccount account);

    void DeletePool(string name);

    void CreateSite(string name, IisBinding binding, string pool, string folder);

    /// <summary>A binding that stays the same keeps its certificate; those of other protocols than http and https are left alone.</summary>
    void SetBindings(string site, IReadOnlyList<IisBinding> bindings);

    void DeleteSite(string name);

    /// <summary>Makes the application, or changes the one that is there.</summary>
    void SetApplication(string site, string path, string pool, string folder);

    void RemoveApplication(string site, string path);

    void StartPool(string name);

    void StopPool(string name);

    void RecyclePool(string name);

    void StartSite(string name);

    void StopSite(string name);
}
