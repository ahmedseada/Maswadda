using System.Security.Principal;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;

namespace Maswadda.Tests.Deploy;

/// <summary>An IIS in memory. <see cref="FailAt"/> makes a step fail before it did anything, as IIS does.</summary>
internal sealed class FakeIis : IIisStore
{
    private long _ids = 1;

    public List<StoredSite> Sites { get; } = [];

    public List<StoredPool> Pools { get; } = [new("DefaultAppPool", IisRunState.Started, IisIdentity.ApplicationPool, "")];

    public List<string> Calls { get; } = [];

    public bool HasAspNetCore { get; set; } = true;

    public bool HasRewrite { get; set; }

    public bool Runs { get; set; } = true;

    /// <summary>The name of a step, for example "CreateSite"; it fails once.</summary>
    public string? FailAt { get; set; }

    public FakeIis WithDefaultSite()
    {
        Sites.Add(new StoredSite("Default Web Site", _ids++, IisRunState.Started, [new("http", "*", 80, "")], [new("/", "DefaultAppPool", @"C:\inetpub\wwwroot")]));
        return this;
    }

    public StoredIis Read() => new([.. Sites], [.. Pools], Runs, HasAspNetCore, HasRewrite);

    /// <summary>Everything that matters, to compare before and after.</summary>
    public string Picture() => string.Join('\n', Sites.Select(s => $"{s.Name} {s.State} {string.Join(',', s.Bindings)} {string.Join(',', s.Applications.OrderBy(a => a.Path, StringComparer.Ordinal))}").Concat(Pools.Select(p => p.ToString())));

    public void CreatePool(string name, IisAccount account)
    {
        Do(nameof(CreatePool));
        Pools.Add(new StoredPool(name, IisRunState.Started, account.Identity, account.UserName));
    }

    public void SetAccount(string pool, IisAccount account)
    {
        Do(nameof(SetAccount));
        Change(pool, p => p with { Identity = account.Identity, UserName = account.UserName });
    }

    public void DeletePool(string name)
    {
        Do(nameof(DeletePool));
        Pools.RemoveAll(p => p.Name == name);
    }

    public void CreateSite(string name, IisBinding binding, string pool, string folder)
    {
        Do(nameof(CreateSite));
        Assert(Directory.Exists(folder));
        Sites.Add(new StoredSite(name, _ids++, IisRunState.Started, [binding], [new("/", pool, folder)]));
    }

    public void SetBindings(string site, IReadOnlyList<IisBinding> bindings)
    {
        Do(nameof(SetBindings));
        ChangeSite(site, s => s with { Bindings = [.. bindings] });
    }

    public void DeleteSite(string name)
    {
        Do(nameof(DeleteSite));
        Sites.RemoveAll(s => s.Name == name);
    }

    public void SetApplication(string site, string path, string pool, string folder)
    {
        Do(nameof(SetApplication));
        Assert(Pools.Any(p => p.Name == pool));
        ChangeSite(site, s => s with { Applications = [.. s.Applications.Where(a => a.Path != path), new(path, pool, folder)] });
    }

    public void RemoveApplication(string site, string path)
    {
        Do(nameof(RemoveApplication));
        Assert(path != "/");
        ChangeSite(site, s => s with { Applications = [.. s.Applications.Where(a => a.Path != path)] });
    }

    public void StartPool(string name)
    {
        Do(nameof(StartPool));
        Change(name, p => p with { State = IisRunState.Started });
    }

    public void StopPool(string name)
    {
        Do(nameof(StopPool));
        Change(name, p => p with { State = IisRunState.Stopped });
    }

    public void RecyclePool(string name) => Do(nameof(RecyclePool));

    public void StartSite(string name)
    {
        Do(nameof(StartSite));
        ChangeSite(name, s => s with { State = IisRunState.Started });
    }

    public void StopSite(string name)
    {
        Do(nameof(StopSite));
        ChangeSite(name, s => s with { State = IisRunState.Stopped });
    }

    private static void Assert(bool isTrue)
    {
        if (!isTrue)
        {
            throw new DeployException("IIS would refuse this.");
        }
    }

    private void Do(string step)
    {
        Calls.Add(step);
        if (FailAt == step)
        {
            FailAt = null;
            throw new DeployException($"{step} failed.");
        }
    }

    private void Change(string pool, Func<StoredPool, StoredPool> change)
    {
        int at = Pools.FindIndex(p => p.Name == pool);
        Assert(at >= 0);
        Pools[at] = change(Pools[at]);
    }

    private void ChangeSite(string site, Func<StoredSite, StoredSite> change)
    {
        int at = Sites.FindIndex(s => s.Name == site);
        Assert(at >= 0);
        Sites[at] = change(Sites[at]);
    }
}

internal sealed class FakeRights : IRights
{
    public Dictionary<string, string[]> Readers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string[]> Writers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Func<string, bool> IsTrusted { get; set; } = _ => true;

    public bool Secure(string folder, bool everyoneReads)
    {
        bool wasThere = Directory.Exists(folder);
        Directory.CreateDirectory(folder);
        return !wasThere || IsTrusted(folder);
    }

    public void LetRead(string folder, IReadOnlyCollection<SecurityIdentifier> readers) => Readers[folder] = [.. readers.Select(r => r.Value)];

    public void LetLog(string folder, IReadOnlyCollection<SecurityIdentifier> writers) => Writers[folder] = [.. writers.Select(r => r.Value)];
}

internal sealed class FakeAccounts : IAccounts
{
    public const string ServiceSid = "S-1-5-21-1-2-3-1001";

    public List<IisAccount> Checked { get; } = [];

    public string? Refusal { get; set; }

    public void Check(IisAccount account)
    {
        Checked.Add(account);
        if (Refusal is not null)
        {
            throw new DeployException(Refusal);
        }
    }

    public SecurityIdentifier? SidOf(string pool, IisIdentity identity, string userName) =>
        identity == IisIdentity.ServiceAccount ? new SecurityIdentifier(ServiceSid) : new WindowsAccounts().SidOf(pool, identity, userName);
}

internal sealed class FakeCaller : IAsCaller
{
    public T Run<T>(Func<T> read) => read();
}

internal sealed class FakeProbe : IProbe
{
    public ProbeAnswer Answer { get; set; } = new(200);

    public List<Uri> Asked { get; } = [];

    public Task<ProbeAnswer> AskAsync(IisBinding binding, Uri address, CancellationToken ct)
    {
        lock (Asked)
        {
            Asked.Add(address);
        }

        return Task.FromResult(Answer);
    }
}

internal sealed class FakeEvents : IWindowsEvents
{
    public List<WindowsEvent> All { get; } = [];

    public IReadOnlyList<WindowsEvent> Read(TimeSpan age, int most) => [.. All.OrderByDescending(e => e.At).Take(most)];
}

/// <summary>The rules over fakes, with real files in a folder of the test.</summary>
internal sealed class IisWorkbench : IDisposable
{
    private int _made;

    public IisWorkbench()
    {
        Places = new DeployPlaces(Path.Combine(Root, "Maswadda"), Path.Combine(Root, "Data", "Deploy"));
        Work = NewWork();
        Work.Open();
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("MaswaddaIis_").FullName;

    public DeployPlaces Places { get; }

    public FakeIis Iis { get; } = new FakeIis().WithDefaultSite();

    public FakeRights Rights { get; } = new();

    public FakeAccounts Accounts { get; } = new();

    public FakeProbe Probe { get; } = new();

    public FakeEvents Events { get; } = new();

    public HashSet<int> TakenPorts { get; } = [];

    public IisWork Work { get; private set; }

    /// <summary>As after a restart of the helper: only the files and IIS know anything.</summary>
    public void Restart() => Work = NewWork();

    public string Net(string name, string? model = "inprocess")
    {
        string folder = Directory.CreateDirectory(Path.Combine(Root, "Sources", $"{name}{_made++}")).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".dll"), "app");
        File.WriteAllText(Path.Combine(folder, name + ".runtimeconfig.json"), """{"runtimeOptions":{"framework":{"name":"Microsoft.AspNetCore.App"}}}""");
        File.WriteAllText(Path.Combine(folder, "web.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration><location path="." inheritInChildApplications="false"><system.webServer>
              <handlers><add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" /></handlers>
              <aspNetCore processPath="dotnet" arguments=".\{name}.dll" stdoutLogEnabled="false" stdoutLogFile=".\logs\stdout"{(model is null ? "" : $" hostingModel=\"{model}\"")} />
            </system.webServer></location></configuration>
            """);
        return folder;
    }

    public string Pages(string index = "<html><head><base href=\"/\"></head></html>")
    {
        string folder = Directory.CreateDirectory(Path.Combine(Root, "Sources", $"pages{_made++}", "assets")).Parent!.FullName;
        File.WriteAllText(Path.Combine(folder, "index.html"), index);
        File.WriteAllText(Path.Combine(folder, "assets", "a.js"), "1");
        return folder;
    }

    public DeployRequest Request(string folder, DeployTarget target, Guid? id = null, string version = "v1", int day = 1, string name = "Shop", DeployKind kind = DeployKind.AspNetCore) =>
        new(id ?? Guid.NewGuid(), name, kind, new DeployVersion(version, new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.Zero), "Release", 3, 3), folder, target);

    public Task<DeployStatus> DeployAsync(DeployRequest request, List<string>? steps = null) => Work.DeployAsync(request, s => steps?.Add(s), CancellationToken.None);

    public string LiveFolder(string site, string path) => Iis.Sites.Single(s => s.Name == site).At(path)!.Folder;

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private IisWork NewWork() => new(Iis, Places, Rights, Accounts, new FakeCaller(), Probe, Events, TimeProvider.System, TakenPorts.Contains);
}
