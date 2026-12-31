using System.Net;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Maswadda.Application.Deploy;
using Microsoft.Web.Administration;

namespace Maswadda.DeployHost;

/// <summary>
/// IIS through Microsoft.Web.Administration, Microsoft's own library, in its version for .NET. It reads and writes the
/// configuration through IIS itself, which checks it and encrypts passwords. Every call opens it anew: others change IIS too.
/// </summary>
internal sealed partial class IisStore : IIisStore
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    public StoredIis Read() => With(server =>
    {
        bool runs = Runs();
        HashSet<string> modules = new(StringComparer.OrdinalIgnoreCase);
        foreach (ConfigurationElement module in server.GetApplicationHostConfiguration().GetSection("system.webServer/globalModules").GetCollection())
        {
            modules.Add(module["name"] as string ?? string.Empty);
        }

        return new StoredIis([.. server.Sites.Select(s => Of(s, runs))], [.. server.ApplicationPools.Select(p => Of(p, runs))], runs, modules.Contains("AspNetCoreModuleV2"), modules.Contains("RewriteModule"));
    });

    public void CreatePool(string name, IisAccount account) => With(server =>
    {
        ApplicationPool pool = server.ApplicationPools.Add(name);
        pool.ManagedRuntimeVersion = string.Empty;
        pool.ManagedPipelineMode = ManagedPipelineMode.Integrated;
        pool.AutoStart = true;
        Set(pool, account);
        server.CommitChanges();
    });

    public void SetAccount(string pool, IisAccount account) => With(server =>
    {
        Set(PoolOf(server, pool), account);
        server.CommitChanges();
    });

    public void DeletePool(string name) => With(server =>
    {
        server.ApplicationPools.Remove(PoolOf(server, name));
        server.CommitChanges();
    });

    public void CreateSite(string name, IisBinding binding, string pool, string folder) => With(server =>
    {
        Site site = server.Sites.Add(name, binding.Protocol, InformationOf(binding), folder);
        site.ServerAutoStart = true;
        site.Applications["/"].ApplicationPoolName = pool;
        server.CommitChanges();
    });

    public void SetBindings(string site, IReadOnlyList<IisBinding> bindings) => With(server =>
    {
        Site changed = SiteOf(server, site);
        List<IisBinding> missing = [.. bindings];
        foreach (Binding there in changed.Bindings.Where(b => b.Protocol is "http" or "https").ToArray())
        {
            if (!missing.Remove(Of(there)))
            {
                changed.Bindings.Remove(there);
            }
        }

        foreach (IisBinding binding in missing)
        {
            changed.Bindings.Add(InformationOf(binding), binding.Protocol);
        }

        server.CommitChanges();
    });

    public void DeleteSite(string name) => With(server =>
    {
        server.Sites.Remove(SiteOf(server, name));
        server.CommitChanges();
    });

    public void SetApplication(string site, string path, string pool, string folder) => With(server =>
    {
        Site changed = SiteOf(server, site);
        Microsoft.Web.Administration.Application application = changed.Applications.FirstOrDefault(a => Names.Same(a.Path, path)) ?? changed.Applications.Add(path, folder);
        VirtualDirectory root = application.VirtualDirectories["/"] ?? application.VirtualDirectories.Add("/", folder);
        application.ApplicationPoolName = pool;
        if (!Names.Same(Environment.ExpandEnvironmentVariables(root.PhysicalPath), folder))
        {
            root.PhysicalPath = folder;
        }

        server.CommitChanges();
    });

    public void RemoveApplication(string site, string path) => With(server =>
    {
        Site changed = SiteOf(server, site);
        if (changed.Applications.FirstOrDefault(a => Names.Same(a.Path, path)) is { } application)
        {
            changed.Applications.Remove(application);
            server.CommitChanges();
        }
    });

    public void StartPool(string name)
    {
        StartIis();
        ChangeAndWait(server => PoolOf(server, name).State, server => PoolOf(server, name).Start(), ObjectState.Started, $"The application pool {name} did not start.");
    }

    public void StopPool(string name) =>
        ChangeAndWait(server => PoolOf(server, name).State, server => PoolOf(server, name).Stop(), ObjectState.Stopped, $"The application pool {name} did not stop in time.");

    public void RecyclePool(string name)
    {
        // A pool that was just made is not started yet, and one that is stopped cannot be recycled.
        StartPool(name);
        With(server => _ = PoolOf(server, name).Recycle());
    }

    public IReadOnlyList<Worker> Workers(string pool)
    {
        int[] ids = With(server =>
        {
            try
            {
                return PoolOf(server, pool).WorkerProcesses.Select(w => w.ProcessId).ToArray();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or NotImplementedException)
            {
                return []; // IIS has not heard of the pool yet, or it runs none
            }
        });
        return [.. ids.Select(WorkerProcesses.Find).OfType<Worker>()];
    }

    public bool Lives(Worker worker) => WorkerProcesses.Find(worker.Id)?.Started == worker.Started;

    public void StartSite(string name)
    {
        StartIis();
        ChangeAndWait(server => SiteOf(server, name).State, server => SiteOf(server, name).Start(), ObjectState.Started, $"The website {name} did not start. Another program may use its port.");
    }

    public void StopSite(string name) =>
        ChangeAndWait(server => SiteOf(server, name).State, server => SiteOf(server, name).Stop(), ObjectState.Stopped, $"The website {name} did not stop in time.");

    internal static string InformationOf(IisBinding binding)
    {
        string address = binding.Address is "" or "*" ? "*" : binding.Address.Contains(':', StringComparison.Ordinal) ? $"[{binding.Address.Trim('[', ']')}]" : binding.Address;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{address}:{binding.Port}:{binding.HostName}");
    }

    /// <summary>"*:80:name" or "[::1]:80:name". Other protocols write what they like.</summary>
    internal static IisBinding BindingOf(string protocol, string information)
    {
        int host = information.LastIndexOf(':');
        int port = host > 0 ? information.LastIndexOf(':', host - 1) : -1;
        return protocol is "http" or "https" or "ftp" && port >= 0 && int.TryParse(information.AsSpan(port + 1, host - port - 1), out int number)
            ? new IisBinding(protocol, information[..port] is "" or "*" ? "*" : information[..port].Trim('[', ']'), number, information[(host + 1)..])
            : new IisBinding(protocol, string.Empty, 0, information);
    }

    private static IisBinding Of(Binding binding) => BindingOf(binding.Protocol, binding.BindingInformation);

    private static StoredSite Of(Site site, bool runs) => new(site.Name, site.Id, runs ? StateOf(() => site.State) : IisRunState.Stopped, [.. site.Bindings.Select(Of)],
        [.. site.Applications.Select(a => new StoredApplication(a.Path, a.ApplicationPoolName, FolderOf(a.VirtualDirectories["/"])))],
        [.. site.Applications.SelectMany(a => a.VirtualDirectories.Where(v => v.Path != "/")).Select(FolderOf)]);

    private static string FolderOf(VirtualDirectory? directory) => Path.TrimEndingDirectorySeparator(Environment.ExpandEnvironmentVariables(directory?.PhysicalPath ?? string.Empty));

    private static StoredPool Of(ApplicationPool pool, bool runs) => new(pool.Name, runs ? StateOf(() => pool.State) : IisRunState.Stopped, pool.ProcessModel.IdentityType switch
    {
        ProcessModelIdentityType.NetworkService => IisIdentity.NetworkService,
        ProcessModelIdentityType.LocalService => IisIdentity.LocalService,
        ProcessModelIdentityType.LocalSystem => IisIdentity.LocalSystem,
        ProcessModelIdentityType.SpecificUser => IisIdentity.ServiceAccount,
        _ => IisIdentity.ApplicationPool
    }, pool.ProcessModel.IdentityType == ProcessModelIdentityType.SpecificUser ? pool.ProcessModel.UserName : string.Empty, (int)pool.ProcessModel.MaxProcesses);

    private static IisRunState StateOf(Func<ObjectState> read)
    {
        try
        {
            return read() switch
            {
                ObjectState.Starting => IisRunState.Starting,
                ObjectState.Started => IisRunState.Started,
                ObjectState.Stopping => IisRunState.Stopping,
                ObjectState.Stopped => IisRunState.Stopped,
                _ => IisRunState.Unknown
            };
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotImplementedException)
        {
            // IIS has not heard of it yet.
            return IisRunState.Unknown;
        }
    }

    private static void Set(ApplicationPool pool, IisAccount account)
    {
        ApplicationPoolProcessModel process = pool.ProcessModel;
        process.IdentityType = account.Identity switch
        {
            IisIdentity.NetworkService => ProcessModelIdentityType.NetworkService,
            IisIdentity.LocalService => ProcessModelIdentityType.LocalService,
            IisIdentity.LocalSystem => ProcessModelIdentityType.LocalSystem,
            IisIdentity.ServiceAccount => ProcessModelIdentityType.SpecificUser,
            _ => ProcessModelIdentityType.ApplicationPoolIdentity
        };
        process.UserName = account.UserName;
        process.Password = account.Password;
    }

    private static Site SiteOf(ServerManager server, string name) => server.Sites.FirstOrDefault(s => Names.Same(s.Name, name)) ?? throw new DeployException("This website is not in IIS any more.");

    private static ApplicationPool PoolOf(ServerManager server, string name) =>
        server.ApplicationPools.FirstOrDefault(p => Names.Same(p.Name, name)) ?? throw new DeployException("This application pool is not in IIS any more.");

    private static bool Runs()
    {
        using var service = new ServiceController("W3SVC");
        return service.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending;
    }

    private static void StartIis()
    {
        if (Runs())
        {
            return;
        }

        try
        {
            using var service = new ServiceController("W3SVC");
            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, Patience);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            throw new DeployException("IIS itself is stopped on this computer and could not be started.", ex);
        }
    }

    /// <summary>IIS does this by the way; the call comes back before it is done.</summary>
    private static void ChangeAndWait(Func<ServerManager, ObjectState> state, Action<ServerManager> change, ObjectState wanted, string problem)
    {
        long end = Environment.TickCount64 + (long)Patience.TotalMilliseconds;
        bool isAsked = false;
        while (true)
        {
            bool done = With(server =>
            {
                IisRunState now = StateOf(() => state(server));
                if (now.ToString() == wanted.ToString())
                {
                    return true;
                }

                if (!isAsked && now is IisRunState.Started or IisRunState.Stopped)
                {
                    change(server);
                    isAsked = true;
                }

                return false;
            });
            if (done)
            {
                return;
            }

            if (Environment.TickCount64 > end)
            {
                throw new DeployException(problem);
            }

            Thread.Sleep(100);
        }
    }

    private static void With(Action<ServerManager> work) => With(server =>
    {
        work(server);
        return true;
    });

    private static T With<T>(Func<ServerManager, T> work)
    {
        // Before the first use of the library: without IIS its parts are not there to be loaded.
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, "inetsrv", "w3wp.exe")))
        {
            throw new DeployException("IIS is not installed on this computer.");
        }

        try
        {
            using var server = new ServerManager();
            return work(server);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or InvalidOperationException or ArgumentException or ServerManagerException or System.ComponentModel.Win32Exception)
        {
            throw new DeployException(ex.HResult switch
            {
                unchecked((int)0x80070020) or unchecked((int)0x800700B7) => "IIS cannot start it: another website or program uses its port.",
                unchecked((int)0x80070005) => "Windows does not allow this change of IIS.",
                unchecked((int)0x80070021) => "Another program changes IIS right now. Try again.",
                _ => $"IIS reports: {ex.Message.Trim()}"
            }, ex);
        }
    }
}
