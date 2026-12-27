using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using Maswadda.Application.TestServers;
using Maswadda.Infrastructure.TestServers;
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

    private static string Program(TestServerBox box) => Path.Combine(box.Folder, "tool", "Maswadda.LauncherTestProgram.exe");

    private static void Install(TestServerBox box) => TestServerKit.PublishApp(Path.Combine(box.Folder, "tool"));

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
