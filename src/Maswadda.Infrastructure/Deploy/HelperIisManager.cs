using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Maswadda.Application.Deploy;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// IIS of this computer through one administrator helper (<c>Maswadda.DeployHost</c>) for as long as this Maswadda runs. Windows
/// asks the user once, when it starts, and not at all when Maswadda is an administrator already.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class HelperIisManager(HelperFolder helper) : IIisManager, IIisVariables, IDisposable
{
    private const int RefusedByUser = 1223;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _connecting = new(1, 1);
    private volatile HelperConnection? _connection;
    private IDisposable? _files;
    private bool _isDisposed;

    public Task<IisReadiness> LookAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        using RegistryKey? service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\W3SVC");
        return new IisReadiness(
            service is not null && File.Exists(Path.Combine(Environment.SystemDirectory, "inetsrv", "w3wp.exe")),
            File.Exists(Path.Combine(programs, "IIS", "Asp.Net Core Module", "V2", "aspnetcorev2.dll")),
            _connection is { IsOpen: true });
    }, ct);

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await _connecting.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_connection is { IsOpen: true })
            {
                return;
            }

            Close();
            await Task.Run(() => StartAsync(ct), ct).ConfigureAwait(false);
        }
        finally
        {
            _connecting.Release();
        }
    }

    public Task<IisPicture> ReadAsync(CancellationToken ct = default) => AskAsync<IisPicture>(new DeployCommand.Read(), null, ct);

    public async Task<IReadOnlyList<InstalledProject>> GetInstalledAsync(CancellationToken ct = default) =>
        await AskAsync<InstalledProject[]>(new DeployCommand.Installed(), null, ct).ConfigureAwait(false);

    public Task<DeployStatus> DeployAsync(DeployRequest request, IProgress<string>? steps = null, CancellationToken ct = default) =>
        AskAsync<DeployStatus>(new DeployCommand.Deploy(request), steps, ct);

    public Task<DeployFolderAnswer> FindFolderAsync(Guid projectId, string name, DeployTarget target, string? folder = null, CancellationToken ct = default) =>
        AskAsync<DeployFolderAnswer>(new DeployCommand.FindFolder(projectId, name, target, folder), null, ct);

    public Task<DeployStatus> SwitchAsync(Guid projectId, string versionId, CancellationToken ct = default) =>
        AskAsync<DeployStatus>(new DeployCommand.Switch(projectId, versionId), null, ct);

    public Task DeleteVersionAsync(Guid projectId, string versionId, CancellationToken ct = default) => DoAsync(new DeployCommand.DeleteVersion(projectId, versionId), ct);

    public Task RemoveAsync(Guid projectId, CancellationToken ct = default) => DoAsync(new DeployCommand.Remove(projectId), ct);

    public async Task<IReadOnlyDictionary<Guid, DeployStatus>> GetStatusAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct = default) =>
        await AskAsync<Dictionary<Guid, DeployStatus>>(new DeployCommand.Status([.. projectIds]), null, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<DeployLogLine>> ReadLogAsync(Guid projectId, int limit = 500, CancellationToken ct = default) =>
        await AskAsync<DeployLogLine[]>(new DeployCommand.Log(projectId, limit), null, ct).ConfigureAwait(false);

    public Task<ChangedFiles> GetChangedFilesAsync(Guid projectId, CancellationToken ct = default) => AskAsync<ChangedFiles>(new DeployCommand.Changed(projectId), null, ct);

    public Task<string> LetSeeFolderAsync(string site, string path, CancellationToken ct = default) => AskAsync<string>(new DeployCommand.LetSee(site, path), null, ct);

    public Task CreatePoolAsync(string name, IisAccount account, CancellationToken ct = default) => DoAsync(new DeployCommand.CreatePool(name, account), ct);

    public Task SetPoolAccountAsync(string name, IisAccount account, CancellationToken ct = default) => DoAsync(new DeployCommand.SetPoolAccount(name, account), ct);

    public Task StartPoolAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.ChangePool(name, PoolAction.Start), ct);

    public Task StopPoolAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.ChangePool(name, PoolAction.Stop), ct);

    public Task RecyclePoolAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.ChangePool(name, PoolAction.Recycle), ct);

    public Task DeletePoolAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.ChangePool(name, PoolAction.Delete), ct);

    public Task CreateSiteAsync(string name, IisBinding binding, string pool, CancellationToken ct = default) => DoAsync(new DeployCommand.CreateSite(name, binding, pool), ct);

    public Task SetSiteBindingsAsync(string name, IReadOnlyList<IisBinding> bindings, CancellationToken ct = default) => DoAsync(new DeployCommand.SetSiteBindings(name, bindings), ct);

    public Task SetFolderAsync(string site, string path, string folder, CancellationToken ct = default) => DoAsync(new DeployCommand.SetFolder(site, path, folder), ct);

    public Task SetPoolOfAsync(string site, string path, string pool, CancellationToken ct = default) => DoAsync(new DeployCommand.SetPoolOf(site, path, pool), ct);

    public Task StartSiteAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.ChangeSite(name, SiteAction.Start), ct);

    public Task StopSiteAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.ChangeSite(name, SiteAction.Stop), ct);

    public Task DeleteSiteAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.ChangeSite(name, SiteAction.Delete), ct);

    public async Task<IReadOnlyList<IisVariable>> GetVariablesAsync(Guid projectId, CancellationToken ct = default) =>
        await AskAsync<IisVariable[]>(new DeployCommand.Variables(projectId), null, ct).ConfigureAwait(false);

    public async Task<string?> RevealVariableAsync(Guid projectId, string name, CancellationToken ct = default) =>
        (await (_connection ?? throw NotConnected()).AskAsync(new DeployCommand.RevealVariable(projectId, name), null, ct).ConfigureAwait(false))?.GetString();

    public Task<VariableResult> SetVariablesAsync(Guid projectId, IReadOnlyList<VariableChange> changes, CancellationToken ct = default) =>
        AskAsync<VariableResult>(new DeployCommand.SetVariables(projectId, changes), null, ct);

    public Task SetComputerVariablesAsync(IReadOnlyList<VariableChange> changes, CancellationToken ct = default) => DoAsync(new DeployCommand.SetComputerVariables(changes), ct);

    public async Task<IReadOnlyList<ComputerVariable>> GetComputerVariablesAsync(CancellationToken ct = default) =>
        await AskAsync<ComputerVariable[]>(new DeployCommand.ComputerVariables(), null, ct).ConfigureAwait(false);

    public Task PutComputerVariableBackAsync(string name, CancellationToken ct = default) => DoAsync(new DeployCommand.PutComputerVariableBack(name), ct);

    public async Task<DateTimeOffset?> GetIisStartAsync(CancellationToken ct = default) =>
        (await (_connection ?? throw NotConnected()).AskAsync(new DeployCommand.IisStart(), null, ct).ConfigureAwait(false))?.Deserialize<DateTimeOffset?>(DeployWire.Json);

    public Task RestartIisAsync(CancellationToken ct = default) => DoAsync(new DeployCommand.RestartIis(), ct);

    public void Dispose()
    {
        _isDisposed = true;
        Close();
    }

    private void Close()
    {
        _connection?.Dispose();
        _connection = null;
        _files?.Dispose();
        _files = null;
    }

    private async Task StartAsync(CancellationToken ct)
    {
        IDisposable files = helper.Hold();
        NamedPipeClientStream? pipe = null;
        Process? process = null;
        try
        {
            // The name is only for this start. Whoever else finds it is sent away by the helper, which knows this process.
            string name = "Maswadda.Deploy." + RandomNumberGenerator.GetHexString(32, lowercase: true);
            process = Start(name);
            pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(StartTimeout);
            Task connecting = pipe.ConnectAsync(limit.Token);
            if (await Task.WhenAny(connecting, process.WaitForExitAsync(limit.Token)).ConfigureAwait(false) != connecting && !limit.IsCancellationRequested)
            {
                await limit.CancelAsync().ConfigureAwait(false);
                throw new DeployException("The helper program for IIS ended at once. It needs .NET 10 with the Desktop Runtime on this computer.");
            }

            await connecting.ConfigureAwait(false);

            // And nobody else can have made that pipe and answer in the helper's place.
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint server) || server != (uint)process.Id)
            {
                throw new DeployException("Another program answered instead of the helper program for IIS, so nothing was sent to it.");
            }

            _connection = await HelperConnection.OpenAsync(pipe, limit.Token).ConfigureAwait(false);
            _files = files;
        }
        catch (Exception ex)
        {
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            files.Dispose();
            throw ex switch
            {
                DeployException => ex,
                OperationCanceledException when ct.IsCancellationRequested => ex,
                OperationCanceledException or IOException or UnauthorizedAccessException or TimeoutException => new DeployException("The helper program for IIS did not answer.", ex),
                Win32Exception { NativeErrorCode: RefusedByUser } => new DeployException("Windows did not get your permission, so IIS cannot be used. Connect again and allow it."),
                Win32Exception => new DeployException("Windows could not start the helper program for IIS.", ex),
                _ => ex
            };
        }
        finally
        {
            process?.Dispose();
        }
    }

    private Process Start(string pipe)
    {
        using var own = Process.GetCurrentProcess();
        bool isAdministrator = Environment.IsPrivilegedProcess;
        var start = new ProcessStartInfo(Path.Combine(helper.Folder, HelperFolder.Program))
        {
            // Not a folder that others can put a library in.
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = !isAdministrator,
            ArgumentList = { pipe, own.Id.ToString(CultureInfo.InvariantCulture), own.StartTime.ToFileTimeUtc().ToString(CultureInfo.InvariantCulture) }
        };
        if (isAdministrator)
        {
            // What .NET reads from here could add code to the helper.
            foreach (string variable in start.Environment.Keys.Where(k => k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase)
                || k.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("COR_", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                start.Environment.Remove(variable);
            }
        }
        else
        {
            start.Verb = HelperVerb;
        }

        return Process.Start(start) ?? throw new DeployException("Windows could not start the helper program for IIS.");
    }

    /// <summary>Tests start it without administrator rights, and it then says no to everything.</summary>
    internal string HelperVerb { get; init; } = "runas";

    private async Task DoAsync(DeployCommand command, CancellationToken ct) =>
        _ = await (_connection ?? throw NotConnected()).AskAsync(command, null, ct).ConfigureAwait(false);

    private async Task<T> AskAsync<T>(DeployCommand command, IProgress<string>? steps, CancellationToken ct)
    {
        JsonElement? result = await (_connection ?? throw NotConnected()).AskAsync(command, steps, ct).ConfigureAwait(false);
        return result is { } value && value.Deserialize<T>(DeployWire.Json) is { } answer ? answer : throw new DeployException("The helper program for IIS gave no answer.");
    }

    private static DeployException NotConnected() => new("Connect to IIS first.");

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint process);
}
