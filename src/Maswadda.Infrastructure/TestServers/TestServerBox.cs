using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Maswadda.Application.TestServers;
using Maswadda.LauncherHost;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.TestServers;

/// <summary>
/// The closed box of one run: a Windows AppContainer without any permission, a job that limits it, and a folder that is all it may
/// write to. Whatever ends Maswadda also ends the processes, because Windows closes the job.
/// </summary>
/// <remarks>
/// Order matters. The lock file is made first and goes with the process that holds it, so a box without one is a leftover
/// (<see cref="CleanUp"/>). Rights are given on the box's own folder only, never on one of the user.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class TestServerBox : IDisposable
{
    public const ulong MaxMemory = 2UL * 1024 * 1024 * 1024;
    public const int MaxProcesses = 32;

    private const string Start = "Maswadda.TestServer.";
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(5);

    /// <summary>What programs need to know of Windows. Nothing else of the user's environment goes in: it can hold secrets.</summary>
    private static readonly string[] OfWindows =
        ["SystemRoot", "windir", "SystemDrive", "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "OS"];

    private readonly ILogger _logger;
    private readonly List<BoxProcess> _processes = [];
    private readonly Lock _gate = new();
    private FileStream? _lock;
    private ProcessJob? _job;
    private IntPtr _sid;
    private bool _hasProfile;
    private bool _isGone;

    private TestServerBox(string root, ILogger logger)
    {
        _logger = logger;
        Name = PrefixOf(root) + Guid.NewGuid().ToString("N")[..12];
        Folder = Path.Combine(root, Name);
        LockFile = Folder + ".lock";
    }

    public string Name { get; }

    public string Folder { get; }

    /// <summary>The folder of names that Windows gives the box, for pipes opened in there.</summary>
    public string PipeFolder { get; private set; } = string.Empty;

    /// <summary>Who the programs in the box are to Windows.</summary>
    public SecurityIdentifier Sid { get; private set; } = null!;

    internal ProcessJob Job => _job!;

    private string LockFile { get; }

    /// <summary>Boxes of another data folder belong to another Maswadda (a test, an exported app) and have another name.</summary>
    internal static string PrefixOf(string root) =>
        $"{Start}{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..8]}.";

    /// <exception cref="TestServerException">Windows did not make it. Nothing is left and nothing may be started then.</exception>
    public static TestServerBox Create(string root, ILogger logger)
    {
        var box = new TestServerBox(root, logger);
        try
        {
            Directory.CreateDirectory(root);
            box._lock = new FileStream(box.LockFile, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            box._job = ProcessJob.TryCreate(new ProcessJobOptions { AllowBreakaway = false, DieOnUnhandledException = true, JobMemoryLimitBytes = MaxMemory, MaxProcesses = MaxProcesses })
                ?? throw new Win32Exception("Windows gave no job to limit it.");
            Marshal.ThrowExceptionForHR(CreateAppContainerProfile(box.Name, "Maswadda Test Server", "A website that is being tested", IntPtr.Zero, 0, out box._sid));
            box._hasProfile = true;
            SecurityIdentifier sid = box.Sid = new SecurityIdentifier(box._sid);
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
            {
                box.PipeFolder = $@"Sessions\{self.SessionId}\AppContainerNamedObjects\{sid}\";
            }

            var folder = new DirectoryInfo(box.Folder);
            folder.Create();
            DirectorySecurity rights = folder.GetAccessControl();
            rights.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            folder.SetAccessControl(rights);
            folder.CreateSubdirectory("tmp");
            return box;
        }
        catch (Exception ex)
        {
            box.Dispose();
            logger.LogWarning(ex, "The box of a test server could not be made.");
            throw new TestServerException($"Windows could not make the closed box, so nothing was started: {ex.Message}", ex);
        }
    }

    /// <summary>Starts a program of the box's folder, or .NET of this PC, in the box. It is in the job before its first instruction.</summary>
    public BoxProcess Run(string commandLine, string folder, Action<string> line, IReadOnlyDictionary<string, string>? environment = null)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in OfWindows)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                all[name] = value;
            }
        }

        string own = Path.Combine(Folder, "tmp");
        (all["PATH"], all["TEMP"], all["TMP"], all["APPDATA"], all["LOCALAPPDATA"], all["USERPROFILE"]) = (Environment.SystemDirectory, own, own, own, own, own);
        (all["USERNAME"], all["COMPUTERNAME"], all["DOTNET_CLI_TELEMETRY_OPTOUT"], all["DOTNET_EnableDiagnostics"]) = ("box", "BOX", "1", "0");
        foreach ((string name, string value) in environment ?? new Dictionary<string, string>())
        {
            all[name] = value;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_isGone, this);
            var process = new BoxProcess(new NativeStart(commandLine, folder) { Environment = all, HasOwnEnvironment = true, Job = _job, Box = _sid }, line);
            _processes.Add(process);
            return process;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_isGone)
            {
                return;
            }

            _isGone = true;
        }

        if (_job is not null)
        {
            _job.Terminate();
            if (!_job.WaitForEmpty(EndTimeout))
            {
                _logger.LogWarning("The processes of {Box} did not end in time.", Name);
            }
        }

        _processes.ForEach(p => p.Dispose());
        _job?.Dispose();
        if (_hasProfile)
        {
            _ = DeleteAppContainerProfile(Name);
        }

        if (_sid != IntPtr.Zero)
        {
            _ = FreeSid(_sid);
            _sid = IntPtr.Zero;
        }

        if (!DeleteFolder(Folder))
        {
            _logger.LogWarning("The folder of {Box} could not be removed; the next start tries again.", Name);
        }

        _lock?.Dispose();
    }

    /// <summary>Removes the boxes of this data folder whose Maswadda is gone: their profiles, folders and rights. Returns how many.</summary>
    public static int CleanUp(string root, ILogger logger)
    {
        string prefix = PrefixOf(root);
        string profiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        string[] names = [.. new[] { root, profiles }.Where(Directory.Exists).SelectMany(f => Directory.EnumerateDirectories(f, prefix + "*")).Select(f => Path.GetFileName(f)!).Distinct(StringComparer.OrdinalIgnoreCase)];
        int removed = 0;
        foreach (string name in names)
        {
            string folder = Path.Combine(root, name);
            if (IsHeld(folder + ".lock"))
            {
                continue;
            }

            _ = DeleteAppContainerProfile(name);
            bool isGone = DeleteFolder(folder);
            removed += isGone ? 1 : 0;
            logger.LogInformation("Removed the leftover box {Box} of a test server: {Done}.", name, isGone);
        }

        return removed;
    }

    /// <summary>Its Maswadda lives and keeps it open. The file goes by itself when that one ends, however it ends.</summary>
    private static bool IsHeld(string lockFile)
    {
        try
        {
            File.Delete(lockFile);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool DeleteFolder(string folder)
    {
        for (int i = 0; i < 40 && Directory.Exists(folder); i++)
        {
            try
            {
                // Links are not followed, here or by Delete: the app could have made one to a folder of the user.
                foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(f => f.IsReadOnly))
                {
                    file.Attributes = FileAttributes.Normal;
                }

                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50); // a scanner still reads it
            }
        }

        return !Directory.Exists(folder);
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    private static extern int CreateAppContainerProfile(string name, string displayName, string description, IntPtr capabilities, int count, out IntPtr sid);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    private static extern int DeleteAppContainerProfile(string name);

    [DllImport("advapi32.dll")]
    private static extern IntPtr FreeSid(IntPtr sid);
}

/// <summary>A program in the box. What it writes comes line by line, on a thread of its own.</summary>
internal sealed class BoxProcess : IDisposable
{
    // Kept open and never written to: many servers end when their standard input ends.
    private readonly AnonymousPipeServerStream _input = new(PipeDirection.Out, HandleInheritability.Inheritable);
    private readonly AnonymousPipeServerStream _output = new(PipeDirection.In, HandleInheritability.Inheritable);
    private readonly NativeProcess _process;
    private readonly Thread _reader;

    public BoxProcess(NativeStart start, Action<string> line)
    {
        try
        {
            _process = NativeProcess.Start(start with { Input = _input.ClientSafePipeHandle, Output = _output.ClientSafePipeHandle });
        }
        catch
        {
            _input.Dispose();
            _output.Dispose();
            throw;
        }

        _input.DisposeLocalCopyOfClientHandle();
        _output.DisposeLocalCopyOfClientHandle();
        _reader = new Thread(() => Read(line)) { IsBackground = true, Name = "Test server output" };
        _reader.Start();
    }

    public int Id => _process.Id;

    public bool HasExited => _process.WaitForExit(0);

    public int ExitCode => _process.ExitCode;

    /// <summary>Call it when the job is empty.</summary>
    public void Dispose()
    {
        _ = _reader.Join(TimeSpan.FromSeconds(2));
        _input.Dispose();
        _output.Dispose();
        _process.Dispose();
    }

    private void Read(Action<string> line)
    {
        var cut = new Launcher.OutputLines();
        var lines = new List<string>();
        byte[] buffer = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = _output.Read(buffer, 0, buffer.Length)) > 0)
            {
                cut.Add(buffer.AsSpan(0, read), lines);
                lines.ForEach(line);
                lines.Clear();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // It ended.
        }

        if (cut.HasRest)
        {
            line(cut.Rest);
        }
    }
}
