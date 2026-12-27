using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.TestServers;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.TestServers;
using Maswadda.Infrastructure.Web;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.TestServers;

/// <summary>Whole runs with a real nginx in the box, reached only over loopback.</summary>
[Trait("Category", "Integration")]
public sealed class TestServersTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaServers_").FullName;
    private readonly HttpApiRequestPort _http = new();
    private readonly TestServerLog _log = new();
    private readonly Said _progress = new();

    private MaswaddaStorageOptions Options => new() { DataDirectory = Path.Combine(_folder, "data") };

    private string Root => Path.Combine(_folder, "data", "TestServers");

    private string Site => Path.Combine(_folder, "my site");

    public void Dispose()
    {
        _http.Dispose();
        output.WriteLine(string.Join('\n', _log.Lines()));
        Directory.Delete(_folder, recursive: true);
    }

    [NginxFact]
    public async Task AStaticSite_IsServedFromACopy_ToThisPcOnly_AndIsGoneOnStop()
    {
        TestServerKit.PublishStatic(Site);
        string rights = new DirectoryInfo(Site).GetAccessControl().GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access);
        ITestServerRun run = await StartAsync();
        Assert.Matches(@"^http://shop\.localhost:\d+/$", run.Address.AbsoluteUri);
        Assert.Null(run.SecureAddress);
        Assert.Equal((200, "static page"), await GetAsync(run.Address));
        Assert.Equal((200, "arabic file"), await GetAsync(run.Address, "/" + Uri.EscapeDataString("صور") + "/" + Uri.EscapeDataString("ملف.txt")));
        Assert.Equal(404, (await GetAsync(run.Address, "/nothing")).Status);
        await File.WriteAllTextAsync(Path.Combine(Site, "index.html"), "changed");
        Assert.Equal((200, "static page"), await GetAsync(run.Address)); // the copy
        IPEndPoint[] doors = [.. IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(l => l.Port == run.Address.Port)];
        Assert.Equal(IPAddress.Loopback, Assert.Single(doors).Address);
        await Eventually(() => _log.Lines().Any(l => l.Contains("404 GET http://shop.localhost", StringComparison.Ordinal)));
        int[] all = ((TestServerRun)run).Box.Job.ProcessIds();
        Assert.True(all.Length >= 3);

        run.Dispose();
        Assert.All(all, id => Assert.False(TestServerKit.IsAlive(id)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
        Assert.Equal(rights, new DirectoryInfo(Site).GetAccessControl().GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access));
        Assert.False(run.Ended.IsCompleted); // it was stopped, it did not fail
        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => client.ConnectAsync(IPAddress.Loopback, run.Address.Port));
        Assert.Contains("Copying… 100%", _progress.All);
    }

    [NginxFact]
    public async Task AnApp_RunsBehindIt_WithTheHostNameAndScheme_AndManyRequestsArriveWhole()
    {
        TestServerKit.PublishApp(Site);
        using ITestServerRun run = await StartAsync(s => s with { Https = true });
        (int status, string body) = await GetAsync(run.Address, "/a?b=1", "shop.example.com");
        Assert.Equal(200, status);
        Assert.StartsWith("app host=shop.example.com scheme=http path=/a?b=1", body, StringComparison.Ordinal);
        Assert.StartsWith($"app host={run.SecureAddress!.Authority} scheme=https", (await GetAsync(run.SecureAddress)).Body, StringComparison.Ordinal);

        byte[] expected = [.. Enumerable.Range(0, 5_000_000).Select(i => (byte)(i * 31 % 251))];
        byte[][] large = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => DownloadAsync(i % 2 == 0 ? run.Address : run.SecureAddress, "/large")));
        Assert.All(large, b => Assert.True(b.AsSpan().SequenceEqual(expected), $"{b.Length} bytes"));
        int[] many = await Task.WhenAll(Enumerable.Range(0, 200).Select(async i => (await GetAsync(run.Address, $"/{i}")).Status));
        Assert.All(many, s => Assert.Equal(200, s));

        // A program that the app starts is in the box, too.
        Assert.Equal(200, (await GetAsync(run.Address, "/helper")).Status);
        TestServerBox box = ((TestServerRun)run).Box;
        await Eventually(() => File.Exists(Path.Combine(box.Folder, "site", "helper.txt")));
        int[] all = box.Job.ProcessIds();
        run.Dispose();
        Assert.All(all, id => Assert.False(TestServerKit.IsAlive(id)));
    }

    [NginxWebAppFact]
    public async Task ARealAspNetCoreApp_SeesHttps_ThroughNginx()
    {
        using ITestServerRun run = await StartAsync(s => s with { Folder = TestServerKit.WebApp!, Https = true });
        (int status, string body) = await GetAsync(run.SecureAddress!, host: "shop.example.com");
        Assert.Equal(200, status);
        Assert.StartsWith("app host=shop.example.com scheme=https process=webapp.exe", body, StringComparison.Ordinal);
    }

    [NginxFact]
    public async Task Https_HasATestCertificate_ThatThePcNeverTrusts_AndSendsHttpOn()
    {
        TestServerKit.PublishStatic(Site);
        foreach (TestCertificateKind kind in Enum.GetValues<TestCertificateKind>())
        {
            using ITestServerRun run = await StartAsync(s => s with { Https = true, RedirectToHttps = true, Certificate = kind });
            ApiAnswer sent = await TestServerKit.GetAsync(_http, run.Address, "/page?x=1");
            Assert.Equal(301, sent.Status);
            Assert.Equal($"{run.SecureAddress}page?x=1", sent.Headers.Single(h => h.Name == "Location").Value);
            Assert.Equal((200, "static page"), await GetAsync(run.SecureAddress!));
            using X509Certificate2 shown = await CertificateAsync(run.SecureAddress!);
            Assert.Equal(kind != TestCertificateKind.WrongName, shown.MatchesHostname("shop.localhost"));
            Assert.Equal(kind == TestCertificateKind.Expired, shown.NotAfter < DateTime.Now);
            Assert.Empty(Directory.EnumerateFiles(Root, "*.key", SearchOption.AllDirectories)); // read by nginx, then deleted
            foreach (StoreName name in new[] { StoreName.My, StoreName.Root })
            {
                using var store = new X509Store(name, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadOnly);
                Assert.Empty(store.Certificates.Find(X509FindType.FindByThumbprint, shown.Thumbprint, validOnly: false));
            }
        }
    }

    [NginxFact]
    public async Task AnOwnCertificate_IsUsedWithItsPassword()
    {
        TestServerKit.PublishStatic(Site);
        foreach (bool isRsa in new[] { true, false })
        {
            string file = Path.Combine(_folder, $"own-{isRsa}.pfx");
            await File.WriteAllBytesAsync(file, OwnPfx(isRsa));
            TestServerException wrong = await Assert.ThrowsAsync<TestServerException>(() => StartAsync(s => s with { Https = true, Own = new OwnCertificate(file, "tr0ub4dor-wrong") }));
            Assert.Contains("password", wrong.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("tr0ub4dor", wrong.ToString(), StringComparison.Ordinal);
            using ITestServerRun run = await StartAsync(s => s with { Https = true, Own = new OwnCertificate(file, "tr0ub4dor") });
            using X509Certificate2 shown = await CertificateAsync(run.SecureAddress!);
            Assert.Equal("CN=own.example.com", shown.Subject);
            Assert.DoesNotContain("tr0ub4dor", string.Join('\n', _log.Lines()), StringComparison.Ordinal);
            Assert.DoesNotContain(Directory.EnumerateFiles(Root, "*", new EnumerationOptions { RecurseSubdirectories = true }).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal) && new FileInfo(f).Length < 100_000),
                f => ReadShared(f).Contains("PRIVATE KEY", StringComparison.Ordinal) || ReadShared(f).Contains("tr0ub4dor", StringComparison.Ordinal));
        }
    }

    [NginxFact]
    public async Task WhenTheAppEnds_TheRunEndsWithItsReason_AndLeavesNothing()
    {
        TestServerKit.PublishApp(Site);
        ITestServerRun run = await StartAsync();
        await Assert.ThrowsAnyAsync<Exception>(async () => { if ((await GetAsync(run.Address, "/end")).Status >= 500) { throw new IOException("502"); } });
        string reason = await run.Ended.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Contains("Exit code 3", reason, StringComparison.Ordinal);
        Assert.Contains("last words", _log.Lines());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
    }

    [NginxFact]
    public async Task AnAppThatNeverListens_AndACancelledStart_LeaveNothing()
    {
        TestServerKit.PublishApp(Site);
        File.Delete(Path.Combine(Site, "Maswadda.LauncherTestProgram.dll"));
        TestServerException broken = await Assert.ThrowsAsync<TestServerException>(() => StartAsync());
        Assert.Contains("ended by itself", broken.Message, StringComparison.Ordinal);
        Assert.NotEmpty(_log.Lines()); // .NET says what is missing
        Assert.Empty(Directory.EnumerateFileSystemEntries(Root));

        Directory.Delete(Site, recursive: true);
        TestServerKit.PublishStatic(Site);
        await using (FileStream big = File.Create(Path.Combine(Site, "big.bin")))
        {
            big.SetLength(300_000_000);
        }

        using var stop = new CancellationTokenSource();
        _progress.On = text => { if (text.StartsWith("Copying", StringComparison.Ordinal)) { stop.Cancel(); } };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StartAsync(ct: stop.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
    }

    [NginxFact]
    public async Task TwoRun_SideBySide_AndTheFirstPortIsKept()
    {
        TestServerKit.PublishStatic(Site);
        int port;
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            port = ((IPEndPoint)free.LocalEndpoint).Port;
        }

        using ITestServerRun one = await StartAsync(s => s with { FirstPort = port });
        using ITestServerRun two = await StartAsync(s => s with { FirstPort = port, Name = "two" });
        Assert.Equal(port, one.Address.Port);
        Assert.NotEqual(port, two.Address.Port);
        Assert.Equal((200, "static page"), await GetAsync(one.Address));
        one.Dispose();
        Assert.Equal((200, "static page"), await GetAsync(two.Address));
    }

    [NginxFact]
    public async Task WhenMaswaddaCrashes_WindowsEndsEveryProcess_AndTheNextStartRemovesTheRest()
    {
        TestServerKit.PublishApp(Site);
        var start = new System.Diagnostics.ProcessStartInfo(TestServerKit.TestProgram) { RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (string argument in new[] { "test-server", Options.DataDirectory, TestServerKit.Nginx!, Site })
        {
            start.ArgumentList.Add(argument);
        }

        using var crashing = System.Diagnostics.Process.Start(start)!;
        try
        {
            var address = new Uri((await crashing.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)))!);
            Assert.Equal(200, (await GetAsync(address)).Status);
            string box = Assert.Single(Directory.EnumerateDirectories(Root));
            int[] all = [.. System.Diagnostics.Process.GetProcesses().Where(p => PathOf(p)?.StartsWith(box, StringComparison.OrdinalIgnoreCase) == true).Select(p => p.Id)];
            Assert.True(all.Length >= 4, $"{all.Length} processes"); // nginx twice, the way in and the app
            var servers = new Maswadda.Infrastructure.TestServers.TestServers(Options);
            await servers.CleanUpAsync();
            Assert.Equal(200, (await GetAsync(address)).Status); // it is in use

            crashing.Kill();
            await Eventually(() => !all.Any(TestServerKit.IsAlive));
            output.WriteLine("Left by the crash: " + string.Join(", ", Directory.EnumerateFileSystemEntries(Root).Concat(Directory.EnumerateFileSystemEntries(box)).Select(Path.GetFileName)));
            Assert.Empty(Directory.EnumerateFiles(Root, "*.key", SearchOption.AllDirectories));
            await servers.CleanUpAsync();
            Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
            Assert.False(Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", Path.GetFileName(box))));
        }
        finally
        {
            crashing.Kill();
        }
    }

    private static string? PathOf(System.Diagnostics.Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    [NginxFact]
    public async Task AChosenPort_IsKept_AndATakenOneStartsNothing()
    {
        TestServerKit.PublishStatic(Site);
        int port = TestServerKit.FreePort();
        for (int i = 0; i < 3; i++)
        {
            // "Test again" at once, with connections that were open to the end.
            using ITestServerRun again = await StartAsync(s => s with { Port = port, FirstPort = 20_000 });
            Assert.Equal(port, again.Address.Port);
            (int Status, string Body)[] all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => GetAsync(again.Address)));
            Assert.All(all, a => Assert.Equal(200, a.Status));
        }

        using ITestServerRun one = await StartAsync(s => s with { Port = port, Https = true });
        Assert.Equal((port, port + 1), (one.Address.Port, one.SecureAddress!.Port));
        TestServerException second = await Assert.ThrowsAsync<TestServerException>(() => StartAsync(s => s with { Port = port, Name = "two" }));
        Assert.Contains($"Port {port} is taken", second.Message, StringComparison.Ordinal);
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(Root).Count()); // the box of the first and its lock
        Assert.Equal((200, "static page"), await GetAsync(one.Address));
    }

    [Fact]
    public async Task APortOfAnotherProgram_IsTaken_OnAnyAddress()
    {
        using var other = new TcpListener(IPAddress.IPv6Loopback, 0); // a browser would ask it first for name.localhost
        other.Start();
        int port = ((IPEndPoint)other.LocalEndpoint).Port;
        var start = new TestServerStart { Folder = Site, Name = "shop", Nginx = "", Port = port };
        TestServerException taken = await Assert.ThrowsAsync<TestServerException>(() => TestServerPortChoice.ListenAsync(start, 0, default));
        Assert.Contains("nothing was started", taken.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentException>(() => TestServerPortChoice.ListenAsync(start with { Network = IPAddress.Any }, 0, default));
        await Assert.ThrowsAsync<ArgumentException>(() => TestServerPortChoice.ListenAsync(start with { Network = IPAddress.IPv6Any }, 0, default));

        // Without a chosen port the network gets the same number as this PC.
        TcpListener[] both = await TestServerPortChoice.ListenAsync(start with { Port = null, FirstPort = port, Network = IPAddress.IPv6Loopback }, 0, default);
        try
        {
            Assert.Equal([IPAddress.Loopback, IPAddress.IPv6Loopback], both.Select(l => ((IPEndPoint)l.LocalEndpoint).Address));
            Assert.Equal(((IPEndPoint)both[0].LocalEndpoint).Port, ((IPEndPoint)both[1].LocalEndpoint).Port);
            Assert.NotEqual(port, ((IPEndPoint)both[0].LocalEndpoint).Port);
        }
        finally
        {
            Array.ForEach(both, l => l.Dispose());
        }
    }

    /// <summary>::1 stands for the address in the network: a test opens nothing beyond this PC.</summary>
    [NginxFact]
    public async Task OpenToTheNetwork_TheAppSeesWhoVisits_AndItClosesAlone()
    {
        TestServerKit.PublishApp(Site);
        using ITestServerRun plain = await StartAsync();
        Assert.Null(plain.NetworkAddress);
        foreach (bool isSecure in new[] { false, true })
        {
            using ITestServerRun run = await StartAsync(s => s with { Network = IPAddress.IPv6Loopback, Https = isSecure });
            Uri main = run.SecureAddress ?? run.Address;
            Assert.Equal(new Uri($"{main.Scheme}://[::1]:{main.Port}/"), run.NetworkAddress);
            Uri network = run.NetworkAddress!;
            Assert.All(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(l => l.Port == main.Port), l => Assert.True(IPAddress.IsLoopback(l.Address)));
            using HttpClient device = Client(IPAddress.IPv6Loopback, network.Port);
            string text = await device.GetStringAsync(network);
            output.WriteLine(text);
            Assert.StartsWith($"app host=[::1]:{network.Port} scheme={network.Scheme} path=/ from=::1 ", text, StringComparison.Ordinal);
            Assert.Contains(" from=127.0.0.1 ", (await GetAsync(main)).Body, StringComparison.Ordinal);
            using var spoofed = new HttpRequestMessage(HttpMethod.Get, network) { Headers = { { "X-Forwarded-For", "127.0.0.1" } } };
            Assert.Contains(" from=127.0.0.1, ::1 ", await (await device.SendAsync(spoofed)).Content.ReadAsStringAsync(), StringComparison.Ordinal);
            byte[][] large = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => device.GetByteArrayAsync(new Uri(network, "/large"))));
            Assert.All(large, b => Assert.Equal(5_000_000, b.Length));

            run.CloseToNetwork();
            Assert.Null(run.NetworkAddress);
            using HttpClient late = Client(IPAddress.IPv6Loopback, network.Port);
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => late.GetStringAsync(network));
            Assert.Equal(200, (await GetAsync(main)).Status);
        }
    }

    [NginxFact]
    public async Task TheApp_ReachesTheOnePort_UntilItIsClosed()
    {
        using var service = new EchoService();
        TestServerKit.PublishApp(Site);
        int inBox = TestServerKit.FreePort();
        await File.WriteAllTextAsync(Path.Combine(Site, "service.txt"), inBox.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using ITestServerRun run = await StartAsync(s => s with { Reach = new TestServerReach(service.Port, inBox) });
        Assert.Equal(service.Port, run.ReachesPort);
        Assert.Equal(200, (await GetAsync(run.Address, "/reach")).Status);
        TestServerException taken = await Assert.ThrowsAsync<TestServerException>(() => StartAsync(s => s with { Reach = new TestServerReach(service.Port, inBox) }));
        Assert.Contains($"needs port {inBox}", taken.Message, StringComparison.Ordinal);

        run.CloseWayOut();
        Assert.Null(run.ReachesPort);
        Assert.Equal(502, (await GetAsync(run.Address, "/reach")).Status);
        Assert.Equal(200, (await GetAsync(run.Address)).Status);
        run.Dispose();
        await Eventually(() => service.Open == 0);
        Assert.DoesNotContain(Directory.EnumerateFiles(@"\\.\pipe\"), p => p.Contains(((TestServerRun)run).Box.Name, StringComparison.Ordinal));
    }

    [NginxFact]
    public async Task ASilentService_IsNamedInTheLog_AndWithoutAYesTheAppReachesNothing()
    {
        TestServerKit.PublishApp(Site);
        int silent = TestServerKit.FreePort();
        int inBox = TestServerKit.FreePort();
        await File.WriteAllTextAsync(Path.Combine(Site, "service.txt"), inBox.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using (ITestServerRun run = await StartAsync(s => s with { Reach = new TestServerReach(silent, inBox) }))
        {
            Assert.Equal(502, (await GetAsync(run.Address, "/reach")).Status);
            await Eventually(() => _log.Lines().Any(l => l.Contains($"nothing answers at 127.0.0.1:{silent}", StringComparison.Ordinal)));
        }

        using ITestServerRun closed = await StartAsync();
        Assert.Null(closed.ReachesPort);
        Assert.Equal(502, (await GetAsync(closed.Address, "/reach")).Status);
    }

    [Fact]
    public async Task WithoutNginx_NothingStarts()
    {
        TestServerKit.PublishStatic(Site);
        TestServerException problem = await Assert.ThrowsAsync<TestServerException>(() => StartAsync(s => s with { Nginx = _folder }));
        Assert.Contains("nginx.exe", problem.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Root));
    }

    private Task<ITestServerRun> StartAsync(Func<TestServerStart, TestServerStart>? change = null, CancellationToken ct = default)
    {
        var start = new TestServerStart { Folder = Site, Name = "shop", Nginx = TestServerKit.Nginx ?? "" };
        return new Maswadda.Infrastructure.TestServers.TestServers(Options).StartAsync(change?.Invoke(start) ?? start, _log, _progress, ct);
    }

    private async Task<(int Status, string Body)> GetAsync(Uri address, string path = "/", string? host = null)
    {
        ApiAnswer answer = await TestServerKit.GetAsync(_http, address, path, host);
        return (answer.Status, answer.Body?.Trim() ?? "");
    }

    private static async Task<byte[]> DownloadAsync(Uri address, string path)
    {
        using HttpClient client = Client(IPAddress.Loopback, address.Port);
        return await client.GetByteArrayAsync(new Uri(address, path));
    }

    private static HttpClient Client(IPAddress address, int port) => new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectCallback = async (_, ct) =>
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(address, port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        },
        SslOptions = new System.Net.Security.SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true }
    });

    private static async Task<X509Certificate2> CertificateAsync(Uri address)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, address.Port);
        await using var secure = new System.Net.Security.SslStream(client.GetStream(), false, (_, _, _, _) => true);
        await secure.AuthenticateAsClientAsync(address.Host);
        return new X509Certificate2(secure.RemoteCertificate!);
    }

    private static byte[] OwnPfx(bool isRsa)
    {
        using RSA rsa = RSA.Create(2048);
        using ECDsa ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = isRsa ? new CertificateRequest("CN=own.example.com", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) : new CertificateRequest("CN=own.example.com", ec, HashAlgorithmName.SHA256);
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        return made.Export(X509ContentType.Pfx, "tr0ub4dor");
    }

    private static string ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(stream).ReadToEnd();
    }

    private static async Task Eventually(Func<bool> done)
    {
        for (int i = 0; !done(); i++)
        {
            Assert.True(i < 400, "It took longer than 20 seconds.");
            await Task.Delay(50);
        }
    }

    private sealed class Said : IProgress<string>
    {
        public ConcurrentQueue<string> All { get; } = new();

        public Action<string>? On { get; set; }

        public void Report(string value)
        {
            All.Enqueue(value);
            On?.Invoke(value);
        }
    }
}
