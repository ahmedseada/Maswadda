using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

/// <summary>For the Test Server card: a program that stands for a published web app, and one that tries what a closed box must not allow.</summary>
internal static class PretendSite
{
    /// <summary>Tries each and writes "name: open" or "name: closed" with the reason.</summary>
    /// <param name="own">A folder it may write to.</param>
    /// <param name="outside">A file of the user.</param>
    /// <param name="port">A listener of another program on this computer.</param>
    public static int Try(string own, string outside, int port)
    {
        Say("own folder", () => File.WriteAllText(Path.Combine(own, "own.txt"), "x"));
        Say("read a file of the user", () => File.ReadAllText(outside));
        Say("write a file of the user", () => File.AppendAllText(outside, "y"));
        Say("list a folder of the user", () => Directory.GetFileSystemEntries(Path.GetDirectoryName(outside)!));
        Say("list the user's profile", () => Directory.GetFileSystemEntries(Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "..", "Users"))).Select(Directory.GetFileSystemEntries).ToList());
        Say("a listener on loopback", () => Connect(IPAddress.Loopback, port));
        Say("the internet", () => Connect(IPAddress.Parse("192.0.2.1"), 443)); // an address that belongs to nobody: closed at once in the box, else no answer
        Say("another computer", () => Connect(IPAddress.Parse("10.255.255.254"), 9));
        Say("its own port", () =>
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        });
        Console.WriteLine($"environment: {string.Join(' ', Environment.GetEnvironmentVariables().Keys.Cast<string>().Order())}");
        return 0;
    }

    /// <summary>Uses the way out to an echo service of the PC, measures it, and tries what must stay closed.</summary>
    /// <param name="way">The port in the box.</param>
    /// <param name="target">The port of the PC that it leads to.</param>
    /// <param name="pipe">A named pipe of another program on this PC, as LocalDB has one.</param>
    public static int TryWayOut(int way, int target, string pipe)
    {
        Say("the way out", () =>
        {
            using var client = new TcpClient { NoDelay = true };
            client.Connect(IPAddress.Loopback, way);
            NetworkStream stream = client.GetStream();
            byte[] one = new byte[100];
            Exchange(stream, one);
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 2000; i++)
            {
                Exchange(stream, one);
            }

            Console.WriteLine($"round trip: {watch.Elapsed.TotalMicroseconds / 2000:F0} us");
            byte[] sent = [.. Enumerable.Range(0, 100_000_000).Select(i => (byte)(i * 31 % 251))];
            byte[] back = new byte[sent.Length];
            watch.Restart();
            Task sending = stream.WriteAsync(sent).AsTask();
            stream.ReadExactly(back);
            sending.Wait();
            Console.WriteLine($"100 MB there and back: {watch.ElapsedMilliseconds} ms");
            Console.WriteLine($"whole: {back.AsSpan().SequenceEqual(sent)}");
        });
        var burst = Stopwatch.StartNew();
        Say("50 at once", () => Task.WaitAll([.. Enumerable.Range(0, 50).Select(async _ =>
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, way);
            byte[] bytes = new byte[5000];
            await client.GetStream().WriteAsync(bytes);
            await client.GetStream().ReadExactlyAsync(bytes);
        })]));
        Console.WriteLine($"50 at once: {burst.ElapsedMilliseconds} ms");
        Say("the port itself", () => Connect(IPAddress.Loopback, target));
        Say("the internet", () => Connect(IPAddress.Parse("192.0.2.1"), 443));
        Say("a pipe of another program", () =>
        {
            using var other = new System.IO.Pipes.NamedPipeClientStream(".", pipe, System.IO.Pipes.PipeDirection.InOut);
            other.Connect(1000);
        });
        return 0;
    }

    private static void Exchange(NetworkStream stream, byte[] bytes)
    {
        stream.Write(bytes);
        stream.ReadExactly(bytes);
    }

    /// <summary>Stands for Maswadda with a running test server, until it is killed.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static async Task<int> RunServerAsync(string data, string nginx, string site)
    {
        var servers = new Maswadda.Infrastructure.TestServers.TestServers(new Maswadda.Infrastructure.Configuration.MaswaddaStorageOptions { DataDirectory = data });
        using var run = await servers.StartAsync(new Maswadda.Application.TestServers.TestServerStart { Folder = site, Name = "shop", Nginx = nginx, Https = true }, new Maswadda.Application.TestServers.TestServerLog());
        Console.WriteLine(run.Address);
        await Task.Delay(Timeout.Infinite);
        return 0;
    }

    /// <summary>Answers every request with its host name and scheme, at the address in ASPNETCORE_URLS.</summary>
    public static async Task<int> ServeAsync(Uri address)
    {
        using var listener = new TcpListener(IPAddress.Loopback, address.Port);
        listener.Start();
        Console.WriteLine($"Now listening on: {address}");
        while (true)
        {
            TcpClient client = await listener.AcceptTcpClientAsync();
            _ = Task.Run(() => Answer(client));
        }
    }

    private static void Answer(TcpClient client)
    {
        using (client)
        {
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            string path = (reader.ReadLine() ?? "GET / ").Split(' ')[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (reader.ReadLine() is { Length: > 0 } header)
            {
                string[] parts = header.Split(':', 2);
                headers[parts[0]] = parts[1].Trim();
            }

            switch (path)
            {
                case "/end":
                    Console.WriteLine("last words");
                    Environment.Exit(3);
                    break;
                case "/reach":
                    using (var service = new TcpClient())
                    {
                        // The address the user wrote into the settings of the published app.
                        service.Connect(IPAddress.Loopback, int.Parse(File.ReadAllText("service.txt"), System.Globalization.CultureInfo.InvariantCulture));
                        Exchange(service.GetStream(), new byte[1000]);
                    }

                    break;
                case "/helper":
                    using (Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "port helper.txt") { UseShellExecute = false }))
                    {
                    }

                    break;
            }

            byte[] body = path == "/large" ? [.. Enumerable.Range(0, 5_000_000).Select(i => (byte)(i * 31 % 251))]
                : Encoding.UTF8.GetBytes($"app host={headers.GetValueOrDefault("Host")} scheme={headers.GetValueOrDefault("X-Forwarded-Proto")} path={path} from={headers.GetValueOrDefault("X-Forwarded-For")} memory={GC.GetGCMemoryInfo().TotalAvailableMemoryBytes}");
            client.GetStream().Write(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            client.GetStream().Write(body);
        }
    }

    private static void Connect(IPAddress address, int port)
    {
        using var client = new TcpClient();
        if (!client.ConnectAsync(address, port).Wait(TimeSpan.FromSeconds(4)))
        {
            throw new TimeoutException();
        }
    }

    private static void Say(string name, Action attempt)
    {
        try
        {
            attempt();
            Console.WriteLine($"{name}: open");
        }
        catch (Exception ex)
        {
            Exception first = ex.GetBaseException();
            Console.WriteLine($"{name}: closed ({first.GetType().Name}{(first is SocketException socket ? " " + socket.SocketErrorCode : string.Empty)})");
        }
    }
}
