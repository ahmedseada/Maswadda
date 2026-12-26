using System.IO;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Maswadda.LauncherHost;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.App.Terminal.Native;

/// <summary>
/// A child process attached to a Windows pseudo console (ConPTY, Windows 10 1809+). Unlike redirected
/// stdin/stdout, the child sees a real console: line editing (PSReadLine), colours, Ctrl+C, prompts and
/// full-screen programs all work. Output is a VT/ANSI byte stream rendered by <see cref="AnsiTerminalControl"/>.
/// </summary>
public sealed class PseudoConsoleProcess : IPseudoTerminal
{
    private IntPtr _hPC;
    private readonly SafeProcessHandle _processHandle;
    private readonly FileStream _input;
    private readonly FileStream _output;
    private readonly ProcessJob? _job;
    private readonly object _writeLock = new();
    private readonly Lock _inputLock = new();
    private Task _lastInput = Task.CompletedTask;
    private int _disposed;

    private PseudoConsoleProcess(IntPtr hPC, SafeProcessHandle processHandle, int processId, FileStream input, FileStream output, ProcessJob? job)
    {
        _hPC = hPC;
        _processHandle = processHandle;
        ProcessId = processId;
        _input = input;
        _output = output;
        _job = job;
    }

    public int ProcessId { get; }

    /// <summary>The job holding the shell and its descendants (null only where jobs are unavailable).</summary>
    public ProcessJob? Job => _job;

    public int ProcessCount => _job?.ActiveProcessCount ?? 1;

    public event Action<byte[], int>? OutputReceived;

    public event Action<int>? Exited;

    public static PseudoConsoleProcess Start(
        string commandLine,
        string workingDirectory,
        short columns,
        short rows,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            throw new PlatformNotSupportedException("The integrated terminal requires Windows 10 version 1809 or later (ConPTY).");
        }

        SafeFileHandle? inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
        IntPtr hPC = IntPtr.Zero;
        IntPtr attrList = IntPtr.Zero;
        IntPtr environmentBlock = IntPtr.Zero;
        SafeProcessHandle? processHandle = null;
        ProcessJob? job = null;

        try
        {
            if (!CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0) ||
                !CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreatePipe failed");
            }

            int hr = CreatePseudoConsole(new Coord { X = Math.Max((short)1, columns), Y = Math.Max((short)1, rows) },
                inputRead, outputWrite, 0, out hPC);
            if (hr != 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attrList = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed");
            }

            if (!UpdateProcThreadAttribute(attrList, 0, (IntPtr)ProcThreadAttributePseudoConsole,
                    hPC, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute failed");
            }

            var si = new StartupInfoEx();
            si.StartupInfo.cb = Marshal.SizeOf<StartupInfoEx>();
            // Standard handles of none: the child takes the pseudo console's, never a handle this process holds.
            si.StartupInfo.dwFlags = StartfUseStdHandles;
            si.lpAttributeList = attrList;

            environmentBlock = BuildEnvironmentBlock(environment);

            // CreateProcessW may modify the command line buffer, so pass a mutable copy. The process is created
            // suspended so it is inside its job before it can run (and start anything) at all.
            char[] cmd = (commandLine + "\0").ToCharArray();
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false,
                    ExtendedStartupInfoPresent | CreateUnicodeEnvironment | CreateSuspended, environmentBlock,
                    workingDirectory, ref si, out ProcessInformation pi))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not start '{commandLine}'");
            }

            processHandle = new SafeProcessHandle(pi.hProcess, ownsHandle: true);

            job = ProcessJob.TryCreate();
            if (job is not null && !job.TryAssign(processHandle))
            {
                job.Dispose();
                job = null;
            }

            ResumeThread(pi.hThread);
            CloseHandle(pi.hThread);

            // conhost duplicated its ends of the pipes; release ours so EOF propagates.
            inputRead.Dispose();
            outputWrite.Dispose();

            var input = new FileStream(inputWrite, FileAccess.Write, 1, isAsync: false);
            var output = new FileStream(outputRead, FileAccess.Read, 1, isAsync: false);

            var pty = new PseudoConsoleProcess(hPC, processHandle, pi.dwProcessId, input, output, job);
            hPC = IntPtr.Zero;
            return pty;
        }
        catch
        {
            if (hPC != IntPtr.Zero)
            {
                ClosePseudoConsole(hPC);
            }

            job?.Dispose();
            processHandle?.Dispose();
            inputRead?.Dispose();
            inputWrite?.Dispose();
            outputRead?.Dispose();
            outputWrite?.Dispose();
            throw;
        }
        finally
        {
            if (attrList != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attrList);
                Marshal.FreeHGlobal(attrList);
            }

            if (environmentBlock != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(environmentBlock);
            }
        }
    }

    /// <summary>Inherited environment plus <paramref name="extra"/>, as a CREATE_UNICODE_ENVIRONMENT block (or null to inherit).</summary>
    private static IntPtr BuildEnvironmentBlock(IReadOnlyDictionary<string, string>? extra)
    {
        if (extra is null || extra.Count == 0)
        {
            return IntPtr.Zero;
        }

        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && key.Length > 0)
            {
                variables[key] = entry.Value as string ?? string.Empty;
            }
        }

        foreach (KeyValuePair<string, string> pair in extra)
        {
            variables[pair.Key] = pair.Value;
        }

        var block = new StringBuilder();
        foreach (KeyValuePair<string, string> pair in variables)
        {
            block.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }

        block.Append('\0');
        return Marshal.StringToHGlobalUni(block.ToString());
    }

    public void StartReading()
    {
        new Thread(ReadLoop) { IsBackground = true, Name = $"pty-read-{ProcessId}" }.Start();
        new Thread(WaitForExitLoop) { IsBackground = true, Name = $"pty-wait-{ProcessId}" }.Start();
    }

    private void ReadLoop()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                int n = _output.Read(buffer, 0, buffer.Length);
                if (n <= 0)
                {
                    break;
                }

                OutputReceived?.Invoke(buffer, n);
            }
        }
        catch
        {
            // Pipe closed on dispose.
        }
    }

    private void WaitForExitLoop()
    {
        SafeProcessHandle handle = _processHandle;
        try
        {
            WaitForSingleObject(handle, Infinite);
            int code = GetExitCodeProcess(handle, out uint c) ? unchecked((int)c) : -1;
            if (Volatile.Read(ref _disposed) == 0)
            {
                // Closing the pseudo console lets the output pipe end (the reader drains what is left).
                CloseConsole();
                Exited?.Invoke(code);
            }
        }
        catch
        {
            // Process watcher must never crash the app.
        }
        finally
        {
            handle.Dispose();
        }
    }

    public void Write(byte[] data)
    {
        if (Volatile.Read(ref _disposed) != 0 || data.Length == 0)
        {
            return;
        }

        // A program that does not read its input (a long paste) stops the write, so it happens elsewhere, in the order of typing.
        lock (_inputLock)
        {
            _lastInput = _lastInput.ContinueWith(_ => WriteNow(data), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private void WriteNow(byte[] data)
    {
        try
        {
            _input.Write(data, 0, data.Length);
            _input.Flush();
        }
        catch (IOException)
        {
            // The shell is ending: typed input goes nowhere.
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Resize(short columns, short rows)
    {
        lock (_writeLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _hPC == IntPtr.Zero)
            {
                return;
            }

            ResizePseudoConsole(_hPC, new Coord { X = Math.Max((short)1, columns), Y = Math.Max((short)1, rows) });
        }
    }

    private void CloseConsole()
    {
        IntPtr hPC;
        lock (_writeLock)
        {
            hPC = _hPC;
            _hPC = IntPtr.Zero;
        }

        if (hPC != IntPtr.Zero)
        {
            ClosePseudoConsole(hPC);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // The job reaches everything the shell started, including programs whose parent already exited.
        if (_job is not null)
        {
            try
            {
                _job.Terminate();
            }
            catch
            {
                // Best effort; KILL_ON_JOB_CLOSE still applies when the handle closes below.
            }

            _job.Dispose();
        }
        else
        {
            try
            {
                using Process process = Process.GetProcessById(ProcessId);
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Already gone.
            }
        }

        // ClosePseudoConsole can block until pending output is drained (before Windows 11 24H2):
        // never block the UI thread that closes a tab.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                CloseConsole();
            }
            catch
            {
            }

            try
            {
                _input.Dispose();
            }
            catch
            {
            }

            try
            {
                _output.Dispose();
            }
            catch
            {
            }
        });
    }

    private const int ProcThreadAttributePseudoConsole = 0x00020016;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateSuspended = 0x00000004;
    private const uint Infinite = 0xFFFFFFFF;
    private const int StartfUseStdHandles = 0x00000100;

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, IntPtr lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, Coord size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string? lpApplicationName, char[] lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment,
        string? lpCurrentDirectory, ref StartupInfoEx lpStartupInfo, out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle hProcess, out uint lpExitCode);
}
