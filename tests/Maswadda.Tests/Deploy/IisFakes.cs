using System.Security.Principal;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;

namespace Maswadda.Tests.Deploy;

/// <summary>An IIS in memory. <see cref="FailAt"/> makes a step fail before it did anything, as IIS does.</summary>
internal sealed partial class FakeIis : IIisStore
{
    private long _ids = 1;
    private int _processes = 100;
    private List<StoredSite> _before = [];
    private List<StoredPool> _poolsBefore = [];

    public List<StoredSite> Sites { get; } = [];

    public List<StoredPool> Pools { get; } = [new("DefaultAppPool", IisRunState.Started, IisIdentity.ApplicationPool, "")];

    public List<string> Calls { get; } = [];

    public bool HasAspNetCore { get; set; } = true;

    public bool HasRewrite { get; set; }

    public bool Runs { get; set; } = true;

    /// <summary>The name of a step, for example "CreateSite"; it fails once.</summary>
    public string? FailAt { get; set; }

    /// <summary>Told before each step.</summary>
    public Action<string>? Before { get; set; }

    /// <summary>The processes of each pool, as IIS counts them, with the applications that each of them knows.</summary>
    public List<FakeWorker> Processes { get; } = [];

    /// <summary>How often the state of a process is asked before an old one has ended.</summary>
    public int OldLives { get; set; }

    /// <summary>The next so many recycles start a process that still has the configuration from before.</summary>
    public int Overtaken { get; set; }

    /// <summary>What was asked while a process from before still lived.</summary>
    public int AskedTooEarly { get; private set; }

    public FakeIis WithDefaultSite(string? folder = null)
    {
        Sites.Add(new StoredSite("Default Web Site", _ids++, IisRunState.Started, [new("http", "*", 80, "")], [new("/", "DefaultAppPool", folder ?? @"C:\inetpub\wwwroot")]));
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
        Remember();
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
        Remember();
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
        Processes.RemoveAll(w => w.Pool == name);
        Change(name, p => p with { State = IisRunState.Stopped });
    }

    public void RecyclePool(string name)
    {
        Do(nameof(RecyclePool));
        foreach (FakeWorker worker in Processes.Where(w => w.Pool == name && w.Left is null))
        {
            worker.Left = OldLives;
        }

        if (Overtaken > 0)
        {
            Overtaken--;
            Start(name, _before);
        }
    }

    public IReadOnlyList<Worker> Workers(string pool) => [.. Processes.Where(w => w.Pool == pool && !w.HasEnded).Select(w => w.Worker)];

    public bool Lives(Worker worker) => Processes.Any(w => w.Worker == worker && !w.HasEnded && (w.Left is null || w.Left-- > 0));

    /// <summary>A request: the oldest process that lives answers, as it does while IIS exchanges them.</summary>
    public FakeWorker? Request(string site, string path)
    {
        if (Sites.Single(s => s.Name == site).At(path) is not { } application || Pools.Single(p => p.Name == application.Pool).State != IisRunState.Started)
        {
            return null;
        }

        if (Processes.Any(w => w.Pool == application.Pool && !w.HasEnded && w.Left is not null))
        {
            AskedTooEarly++;
        }

        return Processes.FirstOrDefault(w => w.Pool == application.Pool && !w.HasEnded) ?? Start(application.Pool, Sites);
    }

    private FakeWorker Start(string pool, IEnumerable<StoredSite> sites)
    {
        StoredPool stored = (sites == _before ? _poolsBefore : Pools).Single(p => p.Name == pool);
        var started = new FakeWorker(pool, new Worker(++_processes, DateTimeOffset.UtcNow, new FakeAccounts().SidOf(pool, stored.Identity, stored.UserName) ?? new SecurityIdentifier("S-1-5-18")), [.. sites]);
        Processes.Add(started);
        return started;
    }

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

    private void Remember() => (_before, _poolsBefore) = ([.. Sites], [.. Pools]);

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
        Before?.Invoke(step);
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

/// <param name="Sites">The configuration that it began with.</param>
internal sealed record FakeWorker(string Pool, Worker Worker, IReadOnlyList<StoredSite> Sites)
{
    /// <summary>Null while it is not told to end.</summary>
    public int? Left { get; set; }

    public bool HasEnded => Left < 0;

    public string? FolderOf(string site, string path) => Sites.FirstOrDefault(s => s.Name == site)?.At(path)?.Folder;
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

    public void LetReadFile(string file, IReadOnlyCollection<SecurityIdentifier> readers) => Readers[file] = [.. readers.Select(r => r.Value)];

    /// <summary>Copy and original, of files that were there before.</summary>
    public Dictionary<string, string> AsThere { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void LetReadToo(string folder, IReadOnlyCollection<SecurityIdentifier> readers) => Readers[folder] = [.. Readers.GetValueOrDefault(folder, []), .. readers.Select(r => r.Value)];

    public void LetAsThere(string original, string copy, bool isRoot) => AsThere[copy] = original;

    public void LetLog(string folder, IReadOnlyCollection<SecurityIdentifier> writers) => Writers[folder] = [.. writers.Select(r => r.Value)];
}

internal sealed partial class FakeAccounts : IAccounts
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
    public SecurityIdentifier User { get; } = new("S-1-5-21-1-2-3-1001");

    /// <summary>Folders that this user may not read, unless they were let.</summary>
    public Func<bool>? MayRead { get; set; }

    public T Run<T>(Func<T> read) => MayRead is { } may && !may() && typeof(T) == typeof(bool) ? default! : read();
}

/// <summary>Asks the processes of the <see cref="FakeIis"/>: a .NET app makes its output file, pages come from the folder that the process knows.</summary>
internal sealed class FakeProbe(FakeIis iis) : IProbe
{
    /// <summary>What an app says that runs.</summary>
    public ProbeAnswer Answer { get; set; } = new(200);

    /// <summary>What the version in a folder says; null for <see cref="Answer"/>.</summary>
    public Func<string, ProbeAnswer?> AnswerOf { get; set; } = _ => null;

    /// <summary>What a .NET app prints when it starts.</summary>
    public string Output { get; set; } = "info: Now listening on: http://localhost:5000\n";

    /// <summary>The app never answers.</summary>
    public bool Hangs { get; set; }

    /// <summary>The app at this path answers only then.</summary>
    public (string Path, Task Until)? Slow { get; set; }

    /// <summary>With such a web.config the app ends when it starts.</summary>
    public Func<string, bool> EndsWith { get; set; } = _ => false;

    /// <summary>How often apps were started, also again after a changed web.config.</summary>
    public int Starts { get; private set; }

    private readonly Dictionary<string, (string Config, int Times)> _started = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Another pool answers so many requests first, as long as IIS does not know the application.</summary>
    public int ElsewhereFirst { get; set; }

    public List<Uri> Asked { get; } = [];

    private bool _ends;

    public async Task<ProbeAnswer> AskAsync(IisBinding binding, Uri address, TimeSpan patience, CancellationToken ct)
    {
        lock (Asked)
        {
            Asked.Add(address);
        }

        if (ElsewhereFirst > 0)
        {
            ElsewhereFirst--;
            return new ProbeAnswer(500, "500.19", "0x80070005");
        }

        if (Find(binding, address) is { } found && iis.Request(found.Site, found.Path) is { } worker && worker.FolderOf(found.Site, found.Path) is { } folder)
        {
            StartApp(folder, worker.Worker.Id);
            if (AnswerOf(folder) is { } its)
            {
                return its;
            }
        }

        if (_ends)
        {
            return new ProbeAnswer(500, "500.30");
        }

        if (Slow is { } slow && address.AbsolutePath.TrimEnd('/') == slow.Path)
        {
            await slow.Until.WaitAsync(ct);
        }

        if (Hangs)
        {
            await Task.WhenAny(Task.Delay(patience, ct));
            ct.ThrowIfCancellationRequested();
            return new ProbeAnswer(0, TimedOut: true);
        }

        return Answer;
    }

    public Task<byte[]?> ReadAsync(IisBinding binding, Uri address, TimeSpan patience, CancellationToken ct)
    {
        string? file = null;
        if (Find(binding, address) is { } found && iis.Request(found.Site, found.Path)?.FolderOf(found.Site, found.Path) is { } folder)
        {
            string rest = address.AbsolutePath[(found.Path.TrimEnd('/').Length + 1)..];
            file = Path.Combine(folder, rest.Length == 0 ? "index.html" : rest.Replace('/', '\\'));
        }

        return Task.FromResult(File.Exists(file) ? File.ReadAllBytes(file) : null);
    }

    private (string Site, string Path)? Find(IisBinding binding, Uri address) =>
        (from site in iis.Sites
         where site.Bindings.Contains(binding)
         from application in site.Applications
         where application.Path == "/" || (address.AbsolutePath + "/").StartsWith(application.Path + "/", StringComparison.OrdinalIgnoreCase)
         orderby application.Path.Length descending
         select ((string, string)?)(site.Name, application.Path)).FirstOrDefault();

    private void StartApp(string folder, int process)
    {
        string config = Path.Combine(folder, "web.config");
        if (File.Exists(config) && System.Xml.Linq.XDocument.Load(config).Descendants("aspNetCore").SingleOrDefault()?.Attribute("stdoutLogFile")?.Value is { } output && Path.IsPathRooted(output))
        {
            string text = File.ReadAllText(config), app = $"{folder} {process}";
            int times = _started.TryGetValue(app, out (string Config, int Times) last) ? last.Times + (last.Config == text ? 0 : 1) : 0;
            _started[app] = (text, times);
            _ends = EndsWith(text);
            string file = $"{output}_{20261230000000 + times}_{process}.log";
            if (!File.Exists(file))
            {
                Starts++;
                File.WriteAllText(file, _ends ? "Unhandled exception. System.InvalidOperationException: a value is wrong\n" : Output);
            }
        }
    }
}

internal sealed class FakeEvents : IWindowsEvents
{
    public List<WindowsEvent> All { get; } = [];

    public IReadOnlyList<WindowsEvent> Read(TimeSpan age, int most) => [.. All.OrderByDescending(e => e.At).Take(most)];
}

/// <summary>System variables in memory, and an IIS that only counts its restarts.</summary>
internal sealed class FakeComputer : IComputer
{
    public Dictionary<string, SystemVariable> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int Restarts { get; private set; }

    public SystemVariable? Read(string name) => Variables.GetValueOrDefault(name);

    public void Write(string name, SystemVariable? variable)
    {
        Variables.Remove(name);
        if (variable is not null)
        {
            Variables[name] = variable;
        }
    }

    public void RestartIis() => Restarts++;

    public DateTimeOffset? IisStart() => null;
}

/// <summary>The rules over fakes, with real files in a folder of the test.</summary>
internal sealed class IisWorkbench : IDisposable
{
    private int _made;

    public IisWorkbench()
    {
        Places = new DeployPlaces(Path.Combine(Root, "Maswadda"), Path.Combine(Root, "Data", "Deploy"));
        Iis = new FakeIis().WithDefaultSite(Directory.CreateDirectory(WwwRoot).FullName);
        Probe = new FakeProbe(Iis);
        Work = NewWork();
        Work.Open();
    }

    public string Root { get; } = Directory.CreateTempSubdirectory("MaswaddaIis_").FullName;

    public DeployPlaces Places { get; }

    /// <summary>The folder of Default Web Site.</summary>
    public string WwwRoot => Path.Combine(Root, "wwwroot");

    public FakeIis Iis { get; }

    public FakeRights Rights { get; } = new();

    public FakeCaller Caller { get; } = new();

    public FakeAccounts Accounts { get; } = new();

    public FakeProbe Probe { get; }

    public FakeEvents Events { get; } = new();

    /// <summary>Short, but long enough for a busy computer.</summary>
    public Patience Patience { get; set; } = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(5));

    public HashSet<int> TakenPorts { get; } = [];

    public FakeComputer Computer { get; } = new();

    public IisWork Work { get; private set; }

    /// <summary>False as with the folder of the app on another drive than Maswadda's.</summary>
    public bool IsOneDisk { get; set; } = true;

    public long FreeSpace { get; set; } = long.MaxValue;

    /// <summary>As after a restart of the helper: only the files and IIS know anything.</summary>
    public void Restart() => Work = NewWork();

    /// <summary>As after a PC that went off: the helper is started anew, and no process lives.</summary>
    public Task RestartPcAsync()
    {
        Iis.Processes.Clear();
        Restart();
        Work.Open();
        return Work.ResumeAsync(CancellationToken.None);
    }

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

    /// <summary>The project's folder of Maswadda, with its output and the copies of what was there before.</summary>
    public string OwnFolder(Guid project) => Directory.GetDirectories(Places.Installed, $"*-{project.ToString("N")[..12]}").Single();

    /// <summary>The folder of a version, as the list says.</summary>
    public string FolderOf(Guid project, string version)
    {
        InstalledEntry entry = new InstalledList(Places, Rights).Find(project)!;
        return Path.Combine(entry.Homes?.GetValueOrDefault(version) ?? Path.Combine(Places.Installed, entry.Folder), entry.Folders[version]);
    }

    /// <summary>The versions whose files are there. Nothing else may be left in the project's folder of Maswadda.</summary>
    public string[] VersionsOf(Guid project)
    {
        InstalledEntry entry = new InstalledList(Places, Rights).Find(project)!;
        Dictionary<string, string> all = entry.Folders.Keys.Where(v => Directory.Exists(FolderOf(project, v))).ToDictionary(v => FolderOf(project, v), v => v, StringComparer.OrdinalIgnoreCase);
        Xunit.Assert.DoesNotContain(Directory.EnumerateDirectories(OwnFolder(project)), f => Path.GetFileName(f) != "logs" && !all.ContainsKey(f));
        return [.. all.Values.Order(StringComparer.Ordinal)];
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private IisWork NewWork() => new(Iis, Places, Rights, Accounts, Caller, Probe, Events, TimeProvider.System, TakenPorts.Contains, Patience, Computer, _ => FreeSpace, (_, _) => IsOneDisk);
}
