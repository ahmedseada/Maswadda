using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.LauncherHost;

/// <summary>
/// A Windows Job Object that contains a terminal shell and everything it starts.
/// Every descendant of a process in a job stays in the job, so terminating the job ends all of them (servers,
/// watchers, programs started with <c>start</c>, orphans whose parent already exited). With KILL_ON_JOB_CLOSE the OS
/// also ends them itself when the last handle closes: when Maswadda exits, crashes or is killed from Task Manager.
/// Breakaway is allowed only for programs that explicitly ask for it (e.g. a browser a dev server opens).
/// </summary>
public sealed class ProcessJob : IDisposable
{
    private readonly SafeJobHandle _handle;
    private int _disposed;

    private ProcessJob(SafeJobHandle handle)
    {
        _handle = handle;
    }

    /// <summary>Creates a kill-on-close job, or returns null where jobs are unavailable (restricted host).</summary>
    public static ProcessJob? TryCreate() => TryCreate(ProcessJobOptions.Terminal);

    /// <summary>
    /// Creates a kill-on-close job with extra limits (used by the validation sandbox: no breakaway, below-normal
    /// priority for every process in the job, no crash dialogs), or returns null where jobs are unavailable.
    /// </summary>
    public static ProcessJob? TryCreate(ProcessJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        SafeJobHandle handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        uint flags = JobObjectLimitKillOnJobClose;
        if (options.AllowBreakaway)
        {
            flags |= JobObjectLimitBreakawayOk;
        }

        if (options.BelowNormalPriority)
        {
            flags |= JobObjectLimitPriorityClass;
        }

        if (options.DieOnUnhandledException)
        {
            flags |= JobObjectLimitDieOnUnhandledException;
        }

        if (options.JobMemoryLimitBytes > 0)
        {
            flags |= JobObjectLimitJobMemory;
        }

        if (options.MaxProcesses > 0)
        {
            flags |= JobObjectLimitActiveProcess;
        }

        var info = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                LimitFlags = flags,
                ActiveProcessLimit = (uint)Math.Max(0, options.MaxProcesses),
                PriorityClass = options.BelowNormalPriority ? BelowNormalPriorityClass : 0
            },
            JobMemoryLimit = (UIntPtr)options.JobMemoryLimitBytes
        };

        int size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformationClass, ptr, (uint)size))
            {
                handle.Dispose();
                return null;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        return new ProcessJob(handle);
    }

    /// <summary>Puts a started (suspended) process, and from then on everything it starts, in the job.</summary>
    public bool TryAssign(SafeProcessHandle processHandle)
    {
        if (Volatile.Read(ref _disposed) != 0 || processHandle.IsInvalid)
        {
            return false;
        }

        return AssignProcessToJobObject(_handle, processHandle.DangerousGetHandle());
    }

    /// <summary>Number of processes in the job that are still alive.</summary>
    public int ActiveProcessCount
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return 0;
            }

            return QueryInformationJobObject(_handle, JobObjectBasicAccountingInformationClass,
                out JobObjectBasicAccountingInformation info, (uint)Marshal.SizeOf<JobObjectBasicAccountingInformation>(), IntPtr.Zero)
                ? (int)info.ActiveProcesses
                : 0;
        }
    }

    /// <summary>The ids of the living processes in the job (at most the first <see cref="MaxListed"/>).</summary>
    public int[] ProcessIds()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return [];
        }

        // Two counts of 4 bytes, then one pointer-sized id each. With more processes than fit, Windows fills what it can.
        int size = 8 + (MaxListed * IntPtr.Size);
        IntPtr list = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt64(list, 0);
            _ = QueryInformationJobObject(_handle, JobObjectBasicProcessIdListClass, list, (uint)size, IntPtr.Zero);
            int[] ids = new int[Math.Min(Marshal.ReadInt32(list, 4), MaxListed)];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = (int)Marshal.ReadIntPtr(list, 8 + (i * IntPtr.Size));
            }

            return ids;
        }
        finally
        {
            Marshal.FreeHGlobal(list);
        }
    }

    /// <summary>Ends every process in the job, including orphaned descendants.</summary>
    public void Terminate(uint exitCode = 1)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        TerminateJobObject(_handle, exitCode);
    }

    /// <summary>Waits until every process in the job has ended. True if it emptied in time.</summary>
    public bool WaitForEmpty(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (ActiveProcessCount > 0)
        {
            if (sw.Elapsed >= timeout)
            {
                return false;
            }

            Thread.Sleep(25);
        }

        return true;
    }

    /// <summary>Closes the job; anything still in it is killed by the OS (KILL_ON_JOB_CLOSE).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _handle.Dispose();
    }

    private const int JobObjectBasicAccountingInformationClass = 1;
    private const int JobObjectBasicProcessIdListClass = 3;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const int MaxListed = 256;
    private const uint JobObjectLimitActiveProcess = 0x00000008;
    private const uint JobObjectLimitPriorityClass = 0x00000020;
    private const uint JobObjectLimitJobMemory = 0x00000200;
    private const uint JobObjectLimitDieOnUnhandledException = 0x00000400;
    private const uint JobObjectLimitBreakawayOk = 0x00000800;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const uint BelowNormalPriorityClass = 0x00004000;

    private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle() : base(true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicAccountingInformation
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeJobHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeJobHandle hJob, int infoClass, IntPtr lpInfo, uint cbInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeJobHandle hJob, int infoClass,
        out JobObjectBasicAccountingInformation lpInfo, uint cbInfoLength, IntPtr lpReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeJobHandle hJob, int infoClass, IntPtr lpInfo, uint cbInfoLength, IntPtr lpReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeJobHandle hJob, IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeJobHandle hJob, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}

/// <summary>Limits for a <see cref="ProcessJob"/>. The defaults match the integrated terminal.</summary>
public sealed record ProcessJobOptions
{
    /// <summary>The terminal's job: programs that ask for it may leave the job (e.g. a browser a dev server opens).</summary>
    public static ProcessJobOptions Terminal { get; } = new();

    /// <summary>The validation sandbox: nothing escapes, low CPU priority, crashes end the process instead of showing a dialog.</summary>
    public static ProcessJobOptions Sandbox { get; } = new() { AllowBreakaway = false, BelowNormalPriority = true, DieOnUnhandledException = true };

    public bool AllowBreakaway { get; init; } = true;

    public bool BelowNormalPriority { get; init; }

    public bool DieOnUnhandledException { get; init; }

    /// <summary>Total committed memory of all processes in the job (0 = no limit).</summary>
    public ulong JobMemoryLimitBytes { get; init; }

    /// <summary>Processes that can live in the job at the same time (0 = no limit). Windows refuses to start one more.</summary>
    public int MaxProcesses { get; init; }
}
