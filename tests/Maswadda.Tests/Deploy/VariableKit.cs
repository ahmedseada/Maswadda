using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.Elements.Conversion;
using Maswadda.Tests.TestDoubles;

namespace Maswadda.Tests.Deploy;

/// <summary>A computer whose variables are only in memory.</summary>
internal sealed class PretendComputer(string computer = "DEV-PC") : IWindowsVariables
{
    public Dictionary<string, string> OfComputer { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, string> OfUser { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string Computer => computer;

    public string User => $@"{computer}\sara";

    public string? Find(string name, VariableTarget where) => (where == VariableTarget.Computer ? OfComputer : OfUser).GetValueOrDefault(name);

    public void SetOfUser(string name, string value) => OfUser[name] = value;

    public bool IsThere(string path) => Folders.Contains(path);
}

/// <summary>The helper's part, in memory: what each installed app gets.</summary>
internal sealed class PretendIisVariables(PretendComputer windows) : IIisVariables
{
    private readonly Dictionary<string, string?> _old = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<Guid, Dictionary<string, VariableChange>> Installed { get; } = [];

    /// <summary>Apps that do not start with new values, and why.</summary>
    public Dictionary<Guid, string> Refuses { get; } = [];

    public List<string> Calls { get; } = [];

    public Task<IReadOnlyList<IisVariable>> GetVariablesAsync(Guid projectId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<IisVariable>>([.. Of(projectId).Values.Where(v => v.Value is not null).Select(v => new IisVariable(v.Name, v.IsSecret ? null : v.Value, v.IsSecret, true, v.SetAt, v.IsOfProject))]);

    public Task<string?> RevealVariableAsync(Guid projectId, string name, CancellationToken ct = default)
    {
        Calls.Add($"reveal {name}");
        return Task.FromResult(Of(projectId).GetValueOrDefault(name)?.Value);
    }

    public Task<VariableResult> SetVariablesAsync(Guid projectId, IReadOnlyList<VariableChange> changes, CancellationToken ct = default)
    {
        Calls.Add($"set {string.Join(',', changes.Select(c => c.Name))}");
        if (Refuses.GetValueOrDefault(projectId) is { } why)
        {
            return Task.FromResult(new VariableResult(new DeployStatus(DeployState.Running), why));
        }

        foreach (VariableChange change in changes)
        {
            if (change.Reach == VariableReach.Nowhere)
            {
                Of(projectId).Remove(change.Name);
            }
            else if (change.Reach == VariableReach.Given || Of(projectId).ContainsKey(change.Name))
            {
                Of(projectId)[change.Name] = change;
            }
        }

        return Task.FromResult(new VariableResult(new DeployStatus(DeployState.Running)));
    }

    public Task SetComputerVariablesAsync(IReadOnlyList<VariableChange> changes, CancellationToken ct = default)
    {
        foreach (VariableChange change in changes)
        {
            Calls.Add($"computer {change.Name}");
            _old.TryAdd(change.Name, windows.OfComputer.GetValueOrDefault(change.Name));
            windows.OfComputer[change.Name] = change.Value!;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ComputerVariable>> GetComputerVariablesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ComputerVariable>>([.. _old.Select(o => new ComputerVariable(o.Key, o.Value is not null))]);

    public Task PutComputerVariableBackAsync(string name, CancellationToken ct = default)
    {
        Calls.Add($"back {name}");
        _old.Remove(name, out string? old);
        windows.OfComputer.Remove(name);
        if (old is not null)
        {
            windows.OfComputer[name] = old;
        }

        return Task.CompletedTask;
    }

    /// <summary>Somebody restarts it outside of Maswadda.</summary>
    public DateTimeOffset? Start { get; set; }

    public Task<DateTimeOffset?> GetIisStartAsync(CancellationToken ct = default) => Task.FromResult(Start);

    public Task RestartIisAsync(CancellationToken ct = default)
    {
        Calls.Add("restart");
        return Task.CompletedTask;
    }

    private Dictionary<string, VariableChange> Of(Guid project) => Installed.TryGetValue(project, out Dictionary<string, VariableChange>? all) ? all : Installed[project] = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A source that says which names its program will ask for. The publish of the tests writes that program, so nothing is built.</summary>
internal static class ReadsFile
{
    private const string Name = "reads.json";

    public static void Write(string folder, params string[] names) => File.WriteAllText(Path.Combine(folder, Name), JsonSerializer.Serialize(names));

    /// <summary>A real program that asks for these, by default as most code does: whoever sets them.</summary>
    public static void WriteProgram(string published, IEnumerable<string> names, EnvironmentVariableTarget? target = null)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("shop"), typeof(object).Assembly);
        TypeBuilder type = assembly.DefineDynamicModule("shop").DefineType("Shop.Program", TypeAttributes.Public);
        ILGenerator code = type.DefineMethod("Read", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
        foreach (string name in names)
        {
            code.Emit(OpCodes.Ldstr, name);
            if (target is { } only)
            {
                code.Emit(OpCodes.Ldc_I4, (int)only);
            }

            code.Emit(OpCodes.Call, typeof(Environment).GetMethod(nameof(Environment.GetEnvironmentVariable), target is null ? [typeof(string)] : [typeof(string), typeof(EnvironmentVariableTarget)])!);
            code.Emit(OpCodes.Pop);
        }

        code.Emit(OpCodes.Ret);
        type.CreateType();
        File.WriteAllText(Path.Combine(published, "shop.runtimeconfig.json"), "{}");
        assembly.Save(Path.Combine(published, "shop.dll"));
    }

    /// <summary>What a publish does; nothing when the source asks for nothing.</summary>
    public static void Copy(string source, string published)
    {
        if (source.Length > 0 && Path.Combine(source, Name) is var file && File.Exists(file))
        {
            WriteProgram(published, JsonSerializer.Deserialize<string[]>(File.ReadAllText(file))!);
        }
    }
}

/// <summary>A Deploy card with small apps in a folder of the test. Their code is only read.</summary>
internal sealed class VariableBench : IDisposable, IVariableCard
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaVariables_").FullName;
    private readonly List<VariableProject> _projects = [];

    public VariableBench(string computer = "DEV-PC")
    {
        Windows = new PretendComputer(computer);
        Iis = new PretendIisVariables(Windows);
        Options = new() { DataDirectory = Path.Combine(_root, "Data") };
        Store = new VariableStore(Options);
        Setter = new VariableSetter(Store, Iis, Windows, new TestSecretProtector(), Clock);
    }

    public Maswadda.Infrastructure.Configuration.MaswaddaStorageOptions Options { get; }

    public string Root => _root;

    public PretendComputer Windows { get; }

    public PretendIisVariables Iis { get; }

    public VariableStore Store { get; }

    public VariableSetter Setter { get; }

    public FakeDateTimeProvider Clock { get; } = new();

    public Guid Id { get; } = Guid.NewGuid();

    public string List => string.Empty;

    public IReadOnlyList<VariableProject> Projects => [.. _projects];

    public bool IsConnected { get; set; } = true;

    public string? ConnectFails { get; set; }

    public IReadOnlyList<string> Websites { get; } = ["Default Web Site", "Payroll"];

    public string StoredText => File.ReadAllText(Path.Combine(Options.DataDirectory, VariableStore.PlaceOf(Id)));

    public Task ConnectAsync(CancellationToken ct)
    {
        IsConnected = ConnectFails is null ? true : throw new DeployException(ConnectFails);
        return Task.CompletedTask;
    }

    public Task<VariableResult> ChangeAsync(Guid project, Func<CancellationToken, Task<VariableResult>> change, CancellationToken ct) => change(ct);

    /// <param name="reads">The names that it asks for once it is published.</param>
    public Guid App(string name, bool isDeployed, params string[] reads) => App(name, isDeployed, null, reads);

    public Guid App(string name, bool isDeployed, IReadOnlyDictionary<string, string>? launch, params string[] reads)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, name.Replace(' ', '-'))).FullName;
        File.WriteAllText(Path.Combine(folder, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        string published = Directory.CreateDirectory(folder + "-published").FullName;
        ReadsFile.Write(folder, reads);
        ReadsFile.Copy(folder, published);
        if (launch is not null)
        {
            Directory.CreateDirectory(Path.Combine(folder, "Properties"));
            File.WriteAllText(Path.Combine(folder, "Properties", "launchSettings.json"), JsonSerializer.Serialize(new { profiles = new { http = new { commandName = "Project", environmentVariables = launch } } }));
        }

        return Add(new VariableProject(Guid.NewGuid(), name, DeployKind.AspNetCore, folder, published, "Release", isDeployed, new IisPool(name, IisRunState.Started, IisIdentity.ApplicationPool, "", [], true)));
    }

    public Guid Add(VariableProject project)
    {
        _projects.Add(project);
        return project.Id;
    }

    public void Change(Guid project, Func<VariableProject, VariableProject> change)
    {
        int at = _projects.FindIndex(p => p.Id == project);
        _projects[at] = change(_projects[at]);
    }

    /// <summary>The same card on another computer, with what an export gives it.</summary>
    public VariableBench Exported(string computer, DeployVariables variables)
    {
        var there = new VariableBench(computer);
        there._projects.AddRange(_projects.Select(p => p with { IsDeployed = false }));
        string file = Path.Combine(there.Options.DataDirectory, VariableStore.PlaceOf(there.Id));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, VariableStore.Write(variables));
        return there;
    }

    public void Dispose()
    {
        Store.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
