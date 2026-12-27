using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Maswadda.Application.ApiRequests;
using Maswadda.Infrastructure.Web;
using Xunit;

namespace Maswadda.Tests.TestServers;

/// <summary>
/// A test that needs nginx for Windows, which is not in the repository. <c>MASWADDA_TEST_NGINX</c> names the folder with nginx.exe;
/// without it the test is skipped. Nothing is downloaded.
/// </summary>
public sealed class NginxFactAttribute : FactAttribute
{
    public NginxFactAttribute()
    {
        if (TestServerKit.Nginx is null)
        {
            Skip = "Needs nginx for Windows: set MASWADDA_TEST_NGINX to the folder with nginx.exe.";
        }
    }
}

/// <summary>Also needs a real published ASP.NET Core app: <c>MASWADDA_TEST_WEBAPP</c>.</summary>
public sealed class NginxWebAppFactAttribute : FactAttribute
{
    public NginxWebAppFactAttribute()
    {
        if (TestServerKit.Nginx is null || TestServerKit.WebApp is null)
        {
            Skip = "Needs nginx for Windows (MASWADDA_TEST_NGINX) and a published ASP.NET Core app (MASWADDA_TEST_WEBAPP).";
        }
    }
}

internal static class TestServerKit
{
    public static string? Nginx { get; } = FolderWith("MASWADDA_TEST_NGINX", "nginx.exe");

    public static string? WebApp { get; } = FolderWith("MASWADDA_TEST_WEBAPP", "*.runtimeconfig.json");

    public static string TestProgram => Path.Combine(AppContext.BaseDirectory, "Maswadda.LauncherTestProgram.exe");

    /// <summary>A folder that looks like a published app and runs the test program.</summary>
    public static string PublishApp(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (string file in ProgramFiles())
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(folder, file));
        }

        File.WriteAllText(Path.Combine(folder, "Maswadda.LauncherTestProgram.runtimeconfig.json"),
            """{"runtimeOptions":{"tfm":"net10.0","frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"},{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}]}}""");
        return folder;
    }

    /// <summary>The test program without its list of libraries, so that only those it needs have to be there.</summary>
    public static IEnumerable<string> ProgramFiles() =>
    [
        "Maswadda.LauncherTestProgram.exe", "Maswadda.LauncherTestProgram.dll", "Maswadda.Infrastructure.dll", "Maswadda.Application.dll", "Maswadda.Domain.dll", "Maswadda.LauncherHost.dll",
        "Microsoft.Extensions.Logging.Abstractions.dll", "Microsoft.Extensions.DependencyInjection.Abstractions.dll"
    ];

    public static string PublishStatic(string folder, string text = "static page")
    {
        Directory.CreateDirectory(Path.Combine(folder, "صور"));
        File.WriteAllText(Path.Combine(folder, "index.html"), text);
        File.WriteAllText(Path.Combine(folder, "صور", "ملف.txt"), "arabic file");
        return folder;
    }

    public static async Task<ApiAnswer> GetAsync(HttpApiRequestPort http, Uri address, string path = "/", string? host = null) =>
        await http.SendAsync(new ApiCall
        {
            Method = "GET",
            Address = new Uri($"{address.Scheme}://127.0.0.1:{address.Port}{path}"),
            Headers = [new ApiHeader("Host", host ?? address.Authority)],
            AcceptLocalCertificate = true,
            FollowsRedirects = false,
            Timeout = TimeSpan.FromSeconds(20)
        });

    public static bool IsAlive(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static int FreePort()
    {
        using var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        return ((IPEndPoint)free.LocalEndpoint).Port;
    }

    private static string? FolderWith(string variable, string file) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } folder && Directory.Exists(folder) && Directory.EnumerateFiles(folder, file).Any() ? folder : null;
}

/// <summary>Stands for a service of this PC, such as a database: it sends back what it gets, on a free port of 127.0.0.1.</summary>
internal sealed class EchoService : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private int _open;

    public EchoService()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync();
                    _ = Task.Run(() => EchoAsync(client));
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // It closes.
            }
        });
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Open => Volatile.Read(ref _open);

    public void Dispose() => _listener.Dispose();

    private async Task EchoAsync(TcpClient client)
    {
        Interlocked.Increment(ref _open);
        try
        {
            using (client)
            {
                client.NoDelay = true;
                await client.GetStream().CopyToAsync(client.GetStream());
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            // The other side went away.
        }
        finally
        {
            Interlocked.Decrement(ref _open);
        }
    }
}
