using System.Collections;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.LauncherHost;

/// <summary>What <see cref="NativeProcess.Start"/> needs beyond what <c>System.Diagnostics.Process</c> offers.</summary>
public sealed record NativeStart(string CommandLine, string Folder)
{
    /// <summary>Added to this process's environment.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>The process is in this job before it runs its first instruction, so nothing it starts can be outside.</summary>
    public ProcessJob? Job { get; init; }

    /// <summary>Leave the job of this process. Windows refuses (error 5) when that job does not allow it.</summary>
    public bool LeaveJob { get; init; }

    /// <summary>Start it as a child of this process instead, so it is in that one's job, not in ours; 0 for a normal child.</summary>
    public int ParentId { get; init; }

    /// <summary>Inheritable handles for standard input and for output and errors together.</summary>
    public SafeHandle? Input { get; init; }

    public SafeHandle? Output { get; init; }

    /// <summary>
    /// The SID of an AppContainer, the closed box of Windows, which the process runs in without any permission; zero for none. Only
    /// <see cref="Input"/> and <see cref="Output"/> are handed over, and it does not start when it is not in that box.
    /// </summary>
    public IntPtr Box { get; init; }

    /// <summary><see cref="Environment"/> is all it gets: nothing of this process's own.</summary>
    public bool HasOwnEnvironment { get; init; }

    /// <summary>A record's own text would show the environment.</summary>
    public override string ToString() => nameof(NativeStart);
}

/// <summary>A process started with CreateProcess, without a window.</summary>
public sealed class NativeProcess : IDisposable
{
    private const int StillActive = 259;
    private const uint CreateSuspended = 0x4;
    private const uint CreateUnicodeEnvironment = 0x400;
    private const uint ExtendedStartupInfoPresent = 0x80000;
    private const uint CreateBreakawayFromJob = 0x1000000;
    private const uint CreateNoWindow = 0x8000000;
    private const int StartfUseStdHandles = 0x100;
    private const int AttributeParentProcess = 0x20000;
    private const int AttributeHandleList = 0x20002;
    private const int AttributeSecurityCapabilities = 0x20009;
    private const uint TokenQuery = 0x8;
    private const int TokenAppContainerSid = 31;
    private const uint AccessCreateProcess = 0x80;
    private const uint AccessQueryLimited = 0x1000;
    private const uint AccessTerminate = 0x1;
    private const uint AccessSynchronize = 0x100000;

    private readonly SafeProcessHandle _handle;

    private NativeProcess(SafeProcessHandle handle, int id)
    {
        _handle = handle;
        Id = id;
        Started = StartOf(handle);
    }

    public int Id { get; }

    /// <summary>When Windows started it (100 ns units); with <see cref="Id"/> it names this process and no later one.</summary>
    public long Started { get; }

    public int ExitCode => GetExitCodeProcess(_handle, out int code) ? code : -1;

    public bool WaitForExit(int milliseconds = -1)
    {
        using WaitHandle ended = ExitHandle();
        return ended.WaitOne(milliseconds);
    }

    /// <summary>Is set when the process ends. Use it only while this object lives.</summary>
    public WaitHandle ExitHandle()
    {
        var ended = new ManualResetEvent(false);
        ended.SafeWaitHandle.Dispose();
        ended.SafeWaitHandle = new SafeWaitHandle(_handle.DangerousGetHandle(), ownsHandle: false);
        return ended;
    }

    public bool Kill() => TerminateProcess(_handle, 1);

    public void Dispose() => _handle.Dispose();

    /// <summary>The running process with this id and start time; null when it ended or when the id now belongs to another one.</summary>
    public static NativeProcess? Find(int id, long started)
    {
        if (id <= 0)
        {
            return null;
        }

        // A process with more rights than ours can still be seen, only not ended.
        SafeProcessHandle handle = OpenProcess(AccessQueryLimited | AccessSynchronize | AccessTerminate, false, id);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            handle = OpenProcess(AccessQueryLimited | AccessSynchronize, false, id);
        }

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        var process = new NativeProcess(handle, id);
        if (process.Started == started && process.ExitCode == StillActive && !process.WaitForExit(0))
        {
            return process;
        }

        process.Dispose();
        return null;
    }

    /// <summary>The start time of the current process, as <see cref="Started"/>.</summary>
    public static long StartOfCurrent()
    {
        using var self = new SafeProcessHandle(-1, ownsHandle: false);
        return StartOf(self);
    }

    /// <summary>True when this process is in a job, which could end everything it starts.</summary>
    public static bool IsInJob()
    {
        using var self = new SafeProcessHandle(-1, ownsHandle: false);
        return IsProcessInJob(self, IntPtr.Zero, out bool inJob) && inJob;
    }

    /// <summary>The user's desktop shell (Explorer), or 0.</summary>
    public static int ShellId()
    {
        IntPtr window = GetShellWindow();
        if (window == IntPtr.Zero)
        {
            return 0;
        }

        _ = GetWindowThreadProcessId(window, out int id);
        return id;
    }

    /// <exception cref="Win32Exception">Windows could not start it.</exception>
    public static NativeProcess Start(NativeStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        IntPtr environment = Marshal.StringToHGlobalUni(EnvironmentBlock(start.Environment, start.HasOwnEnvironment));
        IntPtr attributes = IntPtr.Zero;
        IntPtr parentValue = IntPtr.Zero;
        IntPtr boxValue = IntPtr.Zero;
        IntPtr handleValues = IntPtr.Zero;
        SafeProcessHandle? parent = null;
        try
        {
            var info = new StartupInfoEx();
            info.StartupInfo.Size = Marshal.SizeOf<StartupInfoEx>();
            uint flags = CreateSuspended | CreateUnicodeEnvironment | CreateNoWindow | ExtendedStartupInfoPresent;
            bool hasHandles = start.Input is not null && start.Output is not null;
            if (hasHandles)
            {
                info.StartupInfo.Flags = StartfUseStdHandles;
                info.StartupInfo.Input = start.Input!.DangerousGetHandle();
                info.StartupInfo.Output = info.StartupInfo.Error = start.Output!.DangerousGetHandle();
            }

            if (start.LeaveJob)
            {
                flags |= CreateBreakawayFromJob;
            }

            if (start.ParentId > 0 || start.Box != IntPtr.Zero)
            {
                int count = (start.ParentId > 0 ? 1 : 0) + (start.Box != IntPtr.Zero ? 2 : 0);
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, count, 0, ref size);
                IntPtr list = Marshal.AllocHGlobal(size);
                if (!InitializeProcThreadAttributeList(list, count, 0, ref size))
                {
                    int error = Marshal.GetLastPInvokeError();
                    Marshal.FreeHGlobal(list);
                    throw new Win32Exception(error);
                }

                info.Attributes = attributes = list;
            }

            if (start.ParentId > 0)
            {
                parent = OpenProcess(AccessCreateProcess, false, start.ParentId);
                Check(!parent.IsInvalid);
                parentValue = Marshal.AllocHGlobal(IntPtr.Size);
                Marshal.WriteIntPtr(parentValue, parent.DangerousGetHandle());
                Check(UpdateProcThreadAttribute(attributes, 0, AttributeParentProcess, parentValue, IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
            }

            if (start.Box != IntPtr.Zero)
            {
                if (!hasHandles)
                {
                    throw new ArgumentException("A process in a box needs its input and output.", nameof(start));
                }

                boxValue = Marshal.AllocHGlobal(Marshal.SizeOf<SecurityCapabilities>());
                Marshal.StructureToPtr(new SecurityCapabilities { Sid = start.Box }, boxValue, false); // no capabilities: no network, no libraries
                Check(UpdateProcThreadAttribute(attributes, 0, AttributeSecurityCapabilities, boxValue, Marshal.SizeOf<SecurityCapabilities>(), IntPtr.Zero, IntPtr.Zero));
                handleValues = Marshal.AllocHGlobal(2 * IntPtr.Size);
                Marshal.WriteIntPtr(handleValues, 0, info.StartupInfo.Input);
                Marshal.WriteIntPtr(handleValues, IntPtr.Size, info.StartupInfo.Output);
                Check(UpdateProcThreadAttribute(attributes, 0, AttributeHandleList, handleValues, 2 * IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
            }

            // CreateProcess may write into the command line.
            char[] commandLine = [.. start.CommandLine, '\0'];
            Check(CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, hasHandles, flags, environment, start.Folder, ref info, out ProcessInformation made));
            var process = new NativeProcess(new SafeProcessHandle(made.Process, ownsHandle: true), made.ProcessId);
            using var thread = new SafeProcessHandle(made.Thread, ownsHandle: true);
            if (start.Job is not null && !start.Job.TryAssign(process._handle))
            {
                _ = process.Kill();
                process.Dispose();
                throw new Win32Exception("Windows did not let the app into its job, so it could not be stopped safely.");
            }

            if (start.Box != IntPtr.Zero && !IsInBox(process._handle, start.Box))
            {
                _ = process.Kill();
                process.Dispose();
                throw new Win32Exception("Windows did not put the program in its closed box, so it was not run.");
            }

            _ = ResumeThread(thread);
            return process;
        }
        finally
        {
            if (attributes != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }

            Marshal.FreeHGlobal(parentValue);
            Marshal.FreeHGlobal(boxValue);
            Marshal.FreeHGlobal(handleValues);
            parent?.Dispose();
            Clear(environment);
            Marshal.FreeHGlobal(environment);
        }
    }

    private static bool IsInBox(SafeProcessHandle process, IntPtr box)
    {
        if (!OpenProcessToken(process, TokenQuery, out SafeAccessTokenHandle token))
        {
            token.Dispose();
            return false;
        }

        using (token)
        {
            const int Room = 256;
            IntPtr sid = Marshal.AllocHGlobal(Room);
            try
            {
                Marshal.WriteIntPtr(sid, IntPtr.Zero);
                return GetTokenInformation(token, TokenAppContainerSid, sid, Room, out _) && Marshal.ReadIntPtr(sid) is var found && found != IntPtr.Zero && EqualSid(found, box);
            }
            finally
            {
                Marshal.FreeHGlobal(sid);
            }
        }
    }

    private static string EnvironmentBlock(IReadOnlyDictionary<string, string>? extra, bool isAll)
    {
        var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry pair in isAll ? new Hashtable() : Environment.GetEnvironmentVariables())
        {
            all[(string)pair.Key] = (string?)pair.Value ?? string.Empty;
        }

        foreach ((string name, string value) in extra ?? new Dictionary<string, string>())
        {
            all[name] = value;
        }

        var block = new StringBuilder();
        foreach ((string name, string value) in all)
        {
            block.Append(name).Append('=').Append(value).Append('\0');
        }

        return block.Append('\0').ToString();
    }

    /// <summary>The block can hold secrets; it ends at two zero characters.</summary>
    private static void Clear(IntPtr block)
    {
        for (int i = 0; ; i += 2)
        {
            short value = Marshal.ReadInt16(block, i);
            Marshal.WriteInt16(block, i, 0);
            if (value == 0 && Marshal.ReadInt16(block, i + 2) == 0)
            {
                return;
            }
        }
    }

    private static long StartOf(SafeProcessHandle handle) => GetProcessTimes(handle, out long created, out _, out _, out _) ? created : 0;

    private static void Check(bool ok)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved;
        public IntPtr Desktop;
        public IntPtr Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int WidthChars;
        public int HeightChars;
        public int Fill;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public IntPtr Reserved2;
        public IntPtr Input;
        public IntPtr Output;
        public IntPtr Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityCapabilities
    {
        public IntPtr Sid;
        public IntPtr Capabilities;
        public uint Count;
        public uint Reserved;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr value, int size, out int needed);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EqualSid(IntPtr one, IntPtr other);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string? application, char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string folder, ref StartupInfoEx info, out ProcessInformation made);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long ended, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeProcessHandle thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
}
