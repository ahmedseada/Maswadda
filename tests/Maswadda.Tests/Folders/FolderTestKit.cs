using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.Application.Services;
using Xunit;

namespace Maswadda.Tests.Folders;

/// <summary>A temp folder with a small project in it. Only this folder is ever read or written.</summary>
internal sealed class TestFolder : IDisposable
{
    private readonly List<string> _denied = [];

    public TestFolder()
    {
        Path = Directory.CreateTempSubdirectory("MaswaddaFolder_").FullName;
    }

    public string Path { get; }

    public static TestFolder Project()
    {
        var folder = new TestFolder();
        folder.Write("src/App/Program.cs", "class Program\r\n{\r\n}\r\n");
        folder.Write("src/App/Greeting.cs", "class Greeting { }");
        folder.Write("src/Core/Order.cs", "record Order(int Id);");
        folder.Write("docs/guide.md", "# Guide");
        folder.Write("file10.txt", "ten");
        folder.Write("file2.txt", "two");
        folder.Write("readme.md", "# Shop");
        folder.Write("bin/app.dll", "x");
        folder.Write("node_modules/left-pad/index.js", "x");
        folder.Write("secret.ini", "x");
        File.SetAttributes(folder.At("secret.ini"), FileAttributes.Hidden);
        return folder;
    }

    public string At(string relative) => System.IO.Path.Combine(Path, relative.Replace('/', '\\'));

    public string Write(string relative, string text) => Write(relative, System.Text.Encoding.UTF8.GetBytes(text));

    public string Write(string relative, byte[] bytes)
    {
        string path = At(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A junction, which needs no administrator.</summary>
    public string Link(string relative, string target)
    {
        string path = At(relative);
        using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.WaitForExit();
        Assert.True(Directory.Exists(path));
        return path;
    }

    public string DenyReading(string relative)
    {
        var folder = Directory.CreateDirectory(At(relative));
        Rule(folder, add: true);
        _denied.Add(folder.FullName);
        return folder.FullName;
    }

    public void Dispose()
    {
        _denied.ForEach(d => Rule(new DirectoryInfo(d), add: false));
        foreach (DirectoryInfo link in new DirectoryInfo(Path).EnumerateDirectories("*", SearchOption.TopDirectoryOnly).Where(d => d.LinkTarget is not null))
        {
            link.Delete();
        }

        for (int attempt = 0; attempt < 40 && Directory.Exists(Path); attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50); // a watcher of the test is just letting go
            }
        }
    }

    private static void Rule(DirectoryInfo folder, bool add)
    {
        DirectorySecurity security = folder.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        if (add)
        {
            security.AddAccessRule(rule);
        }
        else
        {
            security.RemoveAccessRule(rule);
        }

        folder.SetAccessControl(security);
    }
}

/// <summary>The real disk until <see cref="Hangs"/>: then no call returns before <see cref="Dispose"/>, as with a network drive that is gone.</summary>
internal sealed class HangingDisk : IFolderDisk, IDisposable
{
    private readonly ManualResetEventSlim _wakes = new();
    private int _calls;

    public volatile bool Hangs = true;

    public int Calls => _calls;

    /// <summary>The thread that must never get here.</summary>
    public Thread? Window { get; set; }

    public FolderListing Read(string path, bool showHidden, CancellationToken ct) => Wait(() => FolderDisk.Instance.Read(path, showHidden, ct));

    public bool FolderExists(string path) => Wait(() => FolderDisk.Instance.FolderExists(path));

    public TextFileRead ReadText(string path, long maxBytes, CancellationToken ct) => Wait(() => FolderDisk.Instance.ReadText(path, maxBytes, ct));

    public TextFileSave WriteText(string path, string text, TextFileFormat format, bool replace) => Wait(() => FolderDisk.Instance.WriteText(path, text, format, replace));

    public void Dispose() => _wakes.Set();

    private T Wait<T>(Func<T> read)
    {
        Assert.NotSame(Window, Thread.CurrentThread);
        Interlocked.Increment(ref _calls);
        if (Hangs)
        {
            _wakes.Wait();
        }

        return read();
    }
}

/// <summary>How long the window's thread was not free: another thread asks it all the time and takes the longest wait for an answer.</summary>
internal sealed class WindowPause : IDisposable
{
    private readonly CancellationTokenSource _end = new();
    private readonly Thread _asking;
    private long _longest;

    public WindowPause()
    {
        Dispatcher window = Dispatcher.CurrentDispatcher;
        _asking = new Thread(() =>
        {
            while (!_end.IsCancellationRequested)
            {
                long asked = Stopwatch.GetTimestamp();
                try
                {
                    window.Invoke(() => { }, DispatcherPriority.Input, _end.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                _longest = Math.Max(_longest, Stopwatch.GetTimestamp() - asked);
                Thread.Sleep(2);
            }
        }) { IsBackground = true };
        _asking.Start();
    }

    public TimeSpan Longest => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _longest));

    public void Dispose() => _end.Cancel();
}

internal static class FolderTestKit
{
    public static async Task UntilAsync(Func<bool> done, string what, int seconds = 20)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, "Waited in vain for: " + what);
            await Task.Delay(10);
        }
    }

    /// <summary>What a user sees in the list: "src &gt;" is an open folder.</summary>
    public static string[] Shown(this FolderRows rows) => [.. rows.Select(r => new string(' ', (int)r.Indent / 14) + (r.IsEntry ? r.Name + (r.IsOpen ? " >" : string.Empty) : $"({r.Text})"))];

    public static FolderRow Row(this FolderTreeViewModel tree, string name) => tree.Rows.Single(r => r.Name == name);
}
