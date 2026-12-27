using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using Maswadda.Application.TestServers;
using Maswadda.Infrastructure.Configuration;
using Maswadda.LauncherHost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.TestServers;

/// <summary>Runs published websites with the user's nginx, each in a <see cref="TestServerBox"/> of its own.</summary>
[SupportedOSPlatform("windows")]
public sealed class TestServers(MaswaddaStorageOptions options, ILogger<TestServers>? logger = null) : ITestServerPort, IDisposable
{
    private static readonly string[] Forwarder = ["Maswadda.LauncherHost.exe", "Maswadda.LauncherHost.dll", "Maswadda.LauncherHost.runtimeconfig.json", "Maswadda.LauncherHost.deps.json"];
    private const string WebPipe = "web";
    private const string SecurePipe = "secure";
    private const string NetworkPipe = "network-";
    private static readonly TimeSpan ServerTimeout = TimeSpan.FromSeconds(20);

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    private int _starting;

    /// <summary>How long an app may take until it listens.</summary>
    internal TimeSpan AppTimeout { get; init; } = TimeSpan.FromSeconds(60);

    internal string Root => Path.Combine(options.DataDirectory, "TestServers");

    public string? NginxProblem(string? folder) => NginxFiles.Problem(folder);

    public Task CleanUpAsync() => Task.Run(() =>
    {
        try
        {
            _ = TestServerBox.CleanUp(Root, _logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Looking for leftovers of test servers failed.");
        }
    });

    public Task<ITestServerRun> StartAsync(TestServerStart start, TestServerLog log, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(log);
        return Task.Run(async () =>
        {
            TestServerBox? box = null;
            TestServerRun? run = null;
            Interlocked.Increment(ref _starting);
            try
            {
                if (NginxFiles.Problem(start.Nginx) is { } problem)
                {
                    throw new TestServerException(problem);
                }

                progress?.Report("Looking at the folder…");
                string inside = Path.GetRelativePath(start.Folder, Root);
                if (!inside.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(inside))
                {
                    throw new TestServerException("Maswadda's own data is in this folder. Choose only the published folder.");
                }

                PublishedSite site = PublishedSite.Read(start.Folder, ct);
                IReadOnlyList<string> secrets = site.FindSecrets(ct);
                (string Certificate, string Key)? certificate = !start.Https ? null : start.Own is { } own ? TestCertificates.Read(own) : TestCertificates.Make(start.Name, start.Certificate);
                box = TestServerBox.Create(Root, _logger);
                await CopyAsync(site, Path.Combine(box.Folder, "site"), progress, ct).ConfigureAwait(false);
                run = await OpenAsync(box, start, site, certificate, secrets, log, progress, ct).ConfigureAwait(false);
                return (ITestServerRun)run;
            }
            catch (Exception ex)
            {
                run?.Dispose();
                box?.Dispose();
                throw ex switch
                {
                    TestServerException or OperationCanceledException => ex,
                    IOException or UnauthorizedAccessException or Win32Exception or SocketException => new TestServerException($"It could not start: {ex.Message}", ex),
                    _ => ex
                };
            }
            finally
            {
                Interlocked.Decrement(ref _starting);
            }
        }, ct);
    }

    /// <summary>The app closes. A start that was just cancelled gets a moment to take its copy away; else the next start of the app does.</summary>
    public void Dispose() => SpinWait.SpinUntil(() => Volatile.Read(ref _starting) == 0, TimeSpan.FromSeconds(3));

    /// <summary>Every file, or an error that names the one that failed.</summary>
    private static async Task CopyAsync(PublishedSite site, string to, IProgress<string>? progress, CancellationToken ct)
    {
        long done = 0;
        long said = -1;
        Directory.CreateDirectory(to);
        foreach (string folder in site.Files.Select(f => Path.GetDirectoryName(f.Path)!).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(Path.Combine(to, folder));
        }

        foreach (SiteFile file in site.Files)
        {
            string source = Path.Combine(site.Folder, file.Path);
            string target = Path.Combine(to, file.Path);
            try
            {
                await using (FileStream from = new(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (FileStream into = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                {
                    await from.CopyToAsync(into, 256 * 1024, ct).ConfigureAwait(false);
                }

                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new TestServerException($"“{file.Path}” could not be copied, so nothing was started: {ex.Message}", ex);
            }

            done += file.Length;
            long percent = site.Bytes == 0 ? 100 : Math.Min(100, done * 100 / site.Bytes);
            if (percent != said)
            {
                said = percent;
                progress?.Report($"Copying… {percent}%");
            }
        }
    }

    private async Task<TestServerRun> OpenAsync(
        TestServerBox box, TestServerStart start, PublishedSite site, (string Certificate, string Key)? certificate, IReadOnlyList<string> secrets, TestServerLog log, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Starting nginx…");
        string nginx = Path.Combine(box.Folder, "nginx");
        string tool = Path.Combine(box.Folder, "tool");
        NginxFiles.Copy(start.Nginx, nginx);
        Directory.CreateDirectory(tool);
        foreach (string file in Forwarder)
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(tool, file));
        }

        // The doors of the PC are opened first and stay, so no port in the box can be the same.
        var doors = new List<TestServerDoor>();
        var networkDoors = new List<TestServerDoor>();
        var run = new TestServerRun(box, doors, networkDoors, nginx, secrets, log, _logger);
        try
        {
            foreach (string pipe in certificate is null ? [WebPipe] : new[] { WebPipe, SecurePipe })
            {
                TcpListener[] listeners = await TestServerPortChoice.ListenAsync(start, doors.Count, ct).ConfigureAwait(false);
                doors.Add(new TestServerDoor(box.PipeFolder + pipe, listeners[0]));
                if (listeners.Length > 1)
                {
                    networkDoors.Add(new TestServerDoor(box.PipeFolder + NetworkPipe + pipe, listeners[1], saysWho: true));
                }
            }

            int[] ports = FreePorts(5);
            string ways = $"{WebPipe}={ports[0]}";
            if (start.Network is not null)
            {
                ways += $" {NetworkPipe}{WebPipe}={ports[3]}{(certificate is null ? string.Empty : $" {NetworkPipe}{SecurePipe}={ports[4]}")}";
            }

            if (start.Reach is { } reach)
            {
                if (TestServerPortChoice.IsTaken(reach.InBox) || ports.Contains(reach.InBox))
                {
                    throw new TestServerException($"The box needs port {reach.InBox} of this PC to reach port {reach.Port}, but another program uses it. Nothing was started.");
                }

                string pipe = box.Name + ".out";
                run.WayOut(new TestServerWayOut(pipe, box.Sid, reach.Port, log.Add), reach.Port);
                ways += $" {BoxForwarder.Out}={reach.InBox}={pipe}";
            }

            int? securePort = certificate is null ? null : ports[1];
            string conf = Path.Combine(nginx, "conf");
            string key = Path.Combine(conf, NginxFiles.KeyFile);
            await File.WriteAllTextAsync(Path.Combine(conf, "nginx.conf"), NginxFiles.Settings(
                start.Name, ports[0], securePort, start.RedirectToHttps && certificate is not null ? doors[1].Port : null, site.App is null ? null : ports[2],
                site.Root.Length == 0 ? "../site" : "../site/" + site.Root,
                start.Network is null ? null : ports[3], start.Network is null || certificate is null ? null : ports[4]), ct).ConfigureAwait(false);
            if (certificate is { } both)
            {
                await File.WriteAllTextAsync(Path.Combine(conf, NginxFiles.CertificateFile), both.Certificate, ct).ConfigureAwait(false);
                await File.WriteAllTextAsync(key, both.Key, ct).ConfigureAwait(false);
            }

            BoxProcess forwarder = box.Run($"\"{Path.Combine(tool, Forwarder[0])}\" {BoxForwarder.Word} {ways}{(securePort is null ? string.Empty : $" {SecurePipe}={securePort}")}", tool, log.Add);
            run.Watch(forwarder, "The way into the box closed by itself. It needs .NET 10 installed on this PC.");
            BoxProcess server = box.Run($"\"{Path.Combine(nginx, NginxFiles.Program)}\" -p ./ -c conf/nginx.conf", nginx, log.Add);
            run.Watch(server, "nginx ended by itself.");
            await UntilAsync(async token => await AnswersAsync(box, ports[0], token).ConfigureAwait(false) && (securePort is null || await SpeaksTlsAsync(box, start.Name, token).ConfigureAwait(false)),
                run, ServerTimeout, "nginx did not answer. Open the log to see what it said.", ct).ConfigureAwait(false);
            File.Delete(key); // nginx has read it; the app starts only now and never sees it

            if (site.AppFile is { } file)
            {
                progress?.Report($"Starting {site.App}…");
                string folder = Path.Combine(box.Folder, "site");
                string program = Path.Combine(folder, file);
                string line = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? $"\"{program}\""
                    : $"\"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe")}\" \"{program}\"";
                BoxProcess app = box.Run(line, folder, log.Add, new Dictionary<string, string>
                {
                    ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{ports[2]}",
                    ["ASPNETCORE_FORWARDEDHEADERS_ENABLED"] = "true" // behind nginx it would else take https for http
                });
                run.Watch(app, $"{site.App} ended by itself.");
                await UntilAsync(token => AnswersAsync(box, ports[2], token), run, AppTimeout,
                    $"{site.App} did not listen on the address it was given. Its settings may name another one (Kestrel › Endpoints or Urls). Open the log to see what it said.", ct).ConfigureAwait(false);
            }

            run.Open(start.Name);
            return run;
        }
        catch
        {
            run.Dispose();
            throw;
        }
    }

    private static async Task UntilAsync(Func<CancellationToken, Task<bool>> isReady, TestServerRun run, TimeSpan timeout, string problem, CancellationToken ct)
    {
        for (long began = Stopwatch.GetTimestamp(); ; await Task.Delay(50, ct).ConfigureAwait(false))
        {
            if (run.Fault() is { } fault)
            {
                throw new TestServerException(fault);
            }

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
            patience.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                if (await isReady(patience.Token).ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or System.Security.Authentication.AuthenticationException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                // Not yet.
            }

            if (Stopwatch.GetElapsedTime(began) > timeout)
            {
                throw new TestServerException(problem);
            }
        }
    }

    private static async Task<bool> AnswersAsync(TestServerBox box, int port, CancellationToken ct)
    {
        await using NamedPipeClientStream pipe = await TestServerDoor.ConnectAsync(box.PipeFolder + BoxForwarder.AskPipe, ct).ConfigureAwait(false);
        byte[] words = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(words, port);
        await pipe.WriteAsync(words, ct).ConfigureAwait(false);
        return await pipe.ReadAsync(words.AsMemory(0, 1), ct).ConfigureAwait(false) == 1 && words[0] == 1;
    }

    /// <summary>The worker of nginx has the key: only then may the file go. Any certificate is fine, it can be a wrong one on purpose.</summary>
    private static async Task<bool> SpeaksTlsAsync(TestServerBox box, string name, CancellationToken ct)
    {
        await using NamedPipeClientStream pipe = await TestServerDoor.ConnectAsync(box.PipeFolder + SecurePipe, ct).ConfigureAwait(false);
        await using var secure = new SslStream(pipe);
        await secure.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = $"{name}.localhost", RemoteCertificateValidationCallback = (_, _, _, _) => true }, ct).ConfigureAwait(false);
        return true;
    }

    private static int[] FreePorts(int count)
    {
        TcpListener[] all = [.. Enumerable.Range(0, count).Select(_ => new TcpListener(IPAddress.Loopback, 0))];
        try
        {
            foreach (TcpListener one in all)
            {
                one.Start();
            }

            return [.. all.Select(l => ((IPEndPoint)l.LocalEndpoint).Port)];
        }
        finally
        {
            foreach (TcpListener one in all)
            {
                one.Dispose();
            }
        }
    }
}

/// <summary>A port of this PC whose connections go through a pipe into the box.</summary>
/// <param name="saysWho">Each connection begins with the address it came from, in the PROXY protocol that nginx reads.</param>
internal sealed class TestServerDoor(string pipe, TcpListener listener, bool saysWho = false) : IDisposable
{
    private const int MaxConnections = 512;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _room = new(MaxConnections);

    public IPEndPoint Address { get; } = (IPEndPoint)listener.LocalEndpoint;

    public int Port => Address.Port;

    /// <summary>Until then connections wait.</summary>
    public void Open() => _ = Task.Run(AcceptAsync);

    public void Dispose()
    {
        _closing.Cancel();
        listener.Dispose();
    }

    /// <summary>The program in the box must not be able to act as the user who asks it.</summary>
    public static async Task<NamedPipeClientStream> ConnectAsync(string pipe, CancellationToken ct)
    {
        var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private byte[] WhoIs(IPEndPoint visitor) => System.Text.Encoding.ASCII.GetBytes(
        $"PROXY {(visitor.AddressFamily == AddressFamily.InterNetworkV6 ? "TCP6" : "TCP4")} {visitor.Address} {Address.Address} {visitor.Port} {Address.Port}\r\n");

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                await _room.WaitAsync(_closing.Token).ConfigureAwait(false);
                TcpClient client = await listener.AcceptTcpClientAsync(_closing.Token).ConfigureAwait(false);
                _ = Task.Run(() => JoinAsync(client));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // It closes.
        }
    }

    private async Task JoinAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                patience.CancelAfter(ConnectTimeout);
                await using NamedPipeClientStream way = await ConnectAsync(pipe, patience.Token).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                if (saysWho)
                {
                    await way.WriteAsync(WhoIs((IPEndPoint)client.Client.RemoteEndPoint!), _closing.Token).ConfigureAwait(false);
                }

                Task answer = way.CopyToAsync(stream, _closing.Token);
                if (await Task.WhenAny(stream.CopyToAsync(way, _closing.Token), answer).ConfigureAwait(false) == answer)
                {
                    client.Client.Shutdown(SocketShutdown.Send); // the whole answer arrives before the end
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or TimeoutException)
        {
            // One of the two went away.
        }
        finally
        {
            _room.Release();
        }
    }
}

/// <summary>A running server: its box, its doors and the look at whether all of it still runs.</summary>
[SupportedOSPlatform("windows")]
internal sealed class TestServerRun(TestServerBox box, IReadOnlyList<TestServerDoor> doors, IReadOnlyList<TestServerDoor> networkDoors, string nginx, IReadOnlyList<string> secrets, TestServerLog log, ILogger logger) : ITestServerRun
{
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(300);

    private readonly List<(BoxProcess Process, string Fault)> _watched = [];
    private readonly TaskCompletionSource<string> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _closing = new();
    private readonly NginxLog[] _logs = [new(Path.Combine(nginx, "logs", "access.log")), new(Path.Combine(nginx, "logs", "error.log"))];
    private readonly Lock _reading = new();
    private TestServerWayOut? _wayOut;
    private int _isDisposed;

    public Uri Address { get; private set; } = null!;

    public Uri? SecureAddress { get; private set; }

    public Uri? NetworkAddress { get; private set; }

    public int? ReachesPort { get; private set; }

    public IReadOnlyList<string> Secrets => secrets;

    public Task<string> Ended => _ended.Task;

    internal TestServerBox Box => box;

    public void Watch(BoxProcess process, string fault) => _watched.Add((process, fault));

    /// <summary>Why it can't go on; null while everything runs.</summary>
    public string? Fault()
    {
        foreach ((BoxProcess process, string fault) in _watched)
        {
            if (process.HasExited)
            {
                return $"{fault} (Exit code {process.ExitCode}.) Open the log to see what it said.";
            }
        }

        return null;
    }

    public void Open(string name)
    {
        Address = new Uri($"http://{name}.localhost:{doors[0].Port}/");
        SecureAddress = doors.Count > 1 ? new Uri($"https://{name}.localhost:{doors[1].Port}/") : null;
        if (networkDoors.Count > 0)
        {
            NetworkAddress = new Uri($"{(networkDoors.Count > 1 ? "https" : "http")}://{networkDoors[^1].Address}/");
        }

        foreach (TestServerDoor door in doors.Concat(networkDoors))
        {
            door.Open();
        }

        _ = Task.Run(LookAsync);
    }

    /// <summary>It goes with the run.</summary>
    public void WayOut(TestServerWayOut way, int port) => (_wayOut, ReachesPort) = (way, port);

    public void CloseToNetwork()
    {
        NetworkAddress = null;
        foreach (TestServerDoor door in networkDoors)
        {
            door.Dispose();
        }
    }

    public void CloseWayOut()
    {
        ReachesPort = null;
        _wayOut?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0)
        {
            return;
        }

        _closing.Cancel();
        foreach (TestServerDoor door in doors)
        {
            door.Dispose();
        }

        foreach (TestServerDoor door in networkDoors)
        {
            door.Dispose();
        }

        _wayOut?.Dispose();
        ReadLogs();
        box.Dispose();
    }

    private async Task LookAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(LookEvery, _closing.Token).ConfigureAwait(false);
                ReadLogs();
                if (Fault() is { } fault && !_closing.IsCancellationRequested)
                {
                    Dispose();
                    _ended.TrySetResult(fault);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // It was stopped.
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            logger.LogDebug(ex, "The look at a test server ended.");
        }
    }

    private void ReadLogs()
    {
        lock (_reading)
        {
            foreach (NginxLog file in _logs)
            {
                file.Read(log.Add);
            }
        }
    }

    /// <summary>A log that nginx writes; it is read piece by piece and emptied before it gets large.</summary>
    private sealed class NginxLog(string path)
    {
        private const long MaxBytes = 8 * 1024 * 1024;

        private readonly Launcher.OutputLines _cut = new();
        private long _at;

        public void Read(Action<string> line)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                if (file.Length < _at)
                {
                    _at = 0;
                }

                // After a burst of requests only the last ones are of use.
                _at = Math.Max(_at, file.Length - (512 * 1024));
                file.Position = _at;
                var lines = new List<string>();
                byte[] buffer = new byte[64 * 1024];
                int read;
                while ((read = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    _at += read;
                    _cut.Add(buffer.AsSpan(0, read), lines);
                }

                if (_at > MaxBytes)
                {
                    file.SetLength(0);
                    _at = 0;
                }

                lines.ForEach(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not there yet, or not any more.
            }
        }
    }
}
