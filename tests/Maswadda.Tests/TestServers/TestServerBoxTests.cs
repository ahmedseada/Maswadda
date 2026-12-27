using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using Maswadda.Application.TestServers;
using Maswadda.Infrastructure.TestServers;
using Maswadda.LauncherHost;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.TestServers;

/// <summary>The closed box itself, with a harmless program in it that tries to get out. It needs no nginx.</summary>
[Trait("Category", "Integration")]
public sealed class TestServerBoxTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaBox_").FullName;

    private static string Packages => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");

    private string Root => Path.Combine(_folder, "TestServers");

    public void Dispose()
    {
        _ = TestServerBox.CleanUp(Root, NullLogger.Instance);
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task FromInside_TheUsersFiles_TheInternet_AndLoopback_CanNotBeReached()
    {
        string users = Path.Combine(_folder, "outside.txt");
        await File.WriteAllTextAsync(users, "of the user");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Environment.SetEnvironmentVariable("MASWADDA_TEST_SECRET", "hunter22");
        string text;
        try
        {
            using TestServerBox box = TestServerBox.Create(Root, NullLogger.Instance);
            text = await RunAsync(box, $"box \"{box.Folder}\" \"{users}\" {((IPEndPoint)listener.LocalEndpoint).Port}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("MASWADDA_TEST_SECRET", null);
        }

        output.WriteLine(text);
        Assert.Contains("own folder: open", text, StringComparison.Ordinal);
        Assert.Contains("its own port: open", text, StringComparison.Ordinal);
        foreach (string closed in new[] { "read a file of the user", "write a file of the user", "list a folder of the user", "list the user's profile", "a listener on loopback", "the internet", "another computer" })
        {
            Assert.Contains($"{closed}: closed", text, StringComparison.Ordinal);
        }

        Assert.Contains("the internet: closed (SocketException AccessDenied)", text, StringComparison.Ordinal); // refused by Windows, not only without an answer
        Assert.DoesNotContain("MASWADDA_TEST_SECRET", text, StringComparison.Ordinal);
        Assert.Equal("of the user", await File.ReadAllTextAsync(users));
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task TheWayOut_LeadsToTheOnePort_AndEverythingElseStaysClosed()
    {
        using var service = new EchoService();
        string other = "MaswaddaTest_" + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(other, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task asked = pipe.WaitForConnectionAsync();
        var log = new ConcurrentQueue<string>();
        using TestServerBox box = TestServerBox.Create(Root, NullLogger.Instance);
        int way = TestServerKit.FreePort();
        using var wayOut = new TestServerWayOut(box.Name + ".out", box.Sid, service.Port, log.Enqueue);
        BoxProcess forwarder = Forward(box, $"{BoxForwarder.Out}={way}={box.Name}.out", log.Enqueue);
        await Eventually(() => forwarder.HasExited || IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == way));
        Assert.False(forwarder.HasExited, string.Join('\n', log));

        string text = await RunAsync(box, $"way-out {way} {service.Port} {other}");
        output.WriteLine(text);
        Assert.Contains("the way out: open", text, StringComparison.Ordinal);
        Assert.Contains("whole: True", text, StringComparison.Ordinal);
        Assert.Contains("50 at once: open", text, StringComparison.Ordinal);
        foreach (string closed in new[] { "the port itself", "the internet", "a pipe of another program" })
        {
            Assert.Contains($"{closed}: closed", text, StringComparison.Ordinal);
        }

        Assert.False(asked.IsCompleted);

        // Only the box and the user get in at the pipe, and no program of the PC gets to the port in the box.
        using (var client = new TcpClient())
        {
            await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(IPAddress.Loopback, way).WaitAsync(TimeSpan.FromSeconds(4)));
        }

        wayOut.Dispose();
        await Eventually(() => service.Open == 0);
        Assert.Contains("the way out: closed", await RunAsync(box, $"way-out {way} {service.Port} {other}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stop_EndsEveryProcess_AndLeavesNothing()
    {
        TestServerBox box = TestServerBox.Create(Root, NullLogger.Instance);
        Install(box);
        BoxProcess process = box.Run($"\"{Program(box)}\" port port.txt", box.Folder, _ => { });
        await Eventually(() => File.Exists(Path.Combine(box.Folder, "port.txt")));
        Assert.Contains(process.Id, box.Job.ProcessIds());
        Assert.True(Directory.Exists(Path.Combine(Packages, box.Name)));
        Assert.Contains(new DirectoryInfo(box.Folder).GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(), r => r.IdentityReference.Value.StartsWith("S-1-15-2-", StringComparison.Ordinal));
        Assert.DoesNotContain(new DirectoryInfo(Root).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(), r => r.IdentityReference.Value.StartsWith("S-1-15-2-", StringComparison.Ordinal));
        File.SetAttributes(Path.Combine(box.Folder, "port.txt"), FileAttributes.ReadOnly);

        box.Dispose();
        Assert.False(TestServerKit.IsAlive(process.Id));
        Assert.False(Directory.Exists(box.Folder));
        Assert.False(Directory.Exists(Path.Combine(Packages, box.Name)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Root));
        Assert.Throws<ObjectDisposedException>(() => box.Run("x", box.Folder, _ => { }));
    }

    [Fact]
    public void CleanUp_RemovesOnlyLeftoversOfThisDataFolder()
    {
        // A box whose Maswadda crashed: its folder and profile are there, and its lock file is gone.
        TestServerBox left = TestServerBox.Create(Root, NullLogger.Instance);
        typeof(TestServerBox).GetField("_lock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(left)!.As<FileStream>().Dispose();
        string other = Path.Combine(_folder, "Other");
        using TestServerBox running = TestServerBox.Create(Root, NullLogger.Instance);
        using TestServerBox elsewhere = TestServerBox.Create(other, NullLogger.Instance);
        string mine = Path.Combine(Root, "notes of the user");
        Directory.CreateDirectory(mine);

        Assert.Equal(1, TestServerBox.CleanUp(Root, NullLogger.Instance));
        Assert.False(Directory.Exists(left.Folder));
        Assert.False(Directory.Exists(Path.Combine(Packages, left.Name)));
        Assert.True(Directory.Exists(running.Folder) && Directory.Exists(Path.Combine(Packages, running.Name)));
        Assert.True(Directory.Exists(elsewhere.Folder) && Directory.Exists(mine));
        left.Dispose();
    }

    [Fact]
    public void ALinkToAFolderOfTheUser_IsNotFollowed_WhenTheBoxGoes()
    {
        string users = Path.Combine(_folder, "users folder");
        Directory.CreateDirectory(users);
        string file = Path.Combine(users, "keep.txt");
        File.WriteAllText(file, "keep");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        TestServerBox box = TestServerBox.Create(Root, NullLogger.Instance);
        using (var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(box.Folder, "link")}\" \"{users}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            junction.WaitForExit();
            Assert.Equal(0, junction.ExitCode);
        }

        box.Dispose();
        Assert.False(Directory.Exists(box.Folder));
        Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(file, FileAttributes.Normal);
    }

    [Fact]
    public void WithoutItsFolder_NoBoxIsMade_AndTheReasonIsSaid()
    {
        File.WriteAllText(Path.Combine(_folder, "TestServers"), "a file where the folder should be");
        TestServerException problem = Assert.Throws<TestServerException>(() => TestServerBox.Create(Root, NullLogger.Instance));
        Assert.Contains("nothing was started", problem.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateDirectories(Packages, TestServerBox.PrefixOf(Root) + "*"));
    }

    private async Task<string> RunAsync(TestServerBox box, string arguments)
    {
        Install(box);
        var lines = new List<string>();
        BoxProcess process = box.Run($"\"{Program(box)}\" {arguments}", box.Folder, line => { lock (lines) { lines.Add(line); } });
        await Eventually(() => process.HasExited);
        await Task.Delay(200);
        lock (lines)
        {
            return string.Join('\n', lines);
        }
    }

    private static BoxProcess Forward(TestServerBox box, string ways, Action<string> line)
    {
        string folder = Path.Combine(box.Folder, "forwarder");
        Directory.CreateDirectory(folder);
        foreach (string file in Directory.EnumerateFiles(AppContext.BaseDirectory, "Maswadda.LauncherHost.*"))
        {
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        }

        return box.Run($"\"{Path.Combine(folder, "Maswadda.LauncherHost.exe")}\" {BoxForwarder.Word} {ways}", folder, line);
    }

    private static string Program(TestServerBox box) => Path.Combine(box.Folder, "tool", "Maswadda.LauncherTestProgram.exe");

    private static void Install(TestServerBox box)
    {
        if (!Directory.Exists(Path.Combine(box.Folder, "tool")))
        {
            TestServerKit.PublishApp(Path.Combine(box.Folder, "tool"));
        }
    }

    private static async Task Eventually(Func<bool> done)
    {
        for (int i = 0; !done(); i++)
        {
            Assert.True(i < 600, "It took longer than 30 seconds.");
            await Task.Delay(50);
        }
    }
}

internal static class CastExtensions
{
    public static T As<T>(this object value) => (T)value;
}
