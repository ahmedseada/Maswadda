using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.DeployHost;

/// <summary>
/// The Maswadda that started this helper: its process, known by its id and its start together because Windows uses ids again,
/// and the user it runs as.
/// </summary>
internal sealed class Caller : IAsCaller, IDisposable
{
    private const uint QueryLimited = 0x1000;
    private const uint Synchronize = 0x100000;
    private const uint TokenRights = 0x2 | 0x4 | 0x8; // duplicate, impersonate, query
    private const int Impersonation = 2;
    private const int ImpersonationToken = 2;

    private readonly SafeProcessHandle _process;
    private readonly SafeAccessTokenHandle _token;

    private Caller(int id, SafeProcessHandle process, SafeAccessTokenHandle token, SecurityIdentifier user)
    {
        Id = id;
        _process = process;
        _token = token;
        User = user;
    }

    public int Id { get; }

    public SecurityIdentifier User { get; }

    /// <returns>Null when this process is not there, or is another one by now.</returns>
    public static Caller? Find(int id, long started)
    {
        SafeProcessHandle process = OpenProcess(QueryLimited | Synchronize, false, id);
        if (process.IsInvalid || !GetProcessTimes(process, out long created, out _, out _, out _) || created != started || !OpenProcessToken(process, TokenRights, out SafeAccessTokenHandle own))
        {
            process.Dispose();
            return null;
        }

        using (own)
        {
            if (!DuplicateTokenEx(own, 0xC, IntPtr.Zero, Impersonation, ImpersonationToken, out SafeAccessTokenHandle token))
            {
                process.Dispose();
                return null;
            }

            using var identity = new WindowsIdentity(token.DangerousGetHandle());
            return new Caller(id, process, token, identity.User!);
        }
    }

    public T Run<T>(Func<T> read) => WindowsIdentity.RunImpersonated(_token, read);

    /// <summary>Ends when the Maswadda that started this has ended.</summary>
    public async Task EndedAsync(CancellationToken ct)
    {
        using var handle = new ManualResetEvent(false);
        handle.SafeWaitHandle = new SafeWaitHandle(_process.DangerousGetHandle(), ownsHandle: false);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => ended.TrySetResult(), null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            await ended.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            wait.Unregister(null);
        }
    }

    /// <summary>A pipe that only this user and administrators can open, on this computer, and that nobody made before.</summary>
    public NamedPipeServerStream Listen(string name)
    {
        var rules = new PipeSecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rules.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        rules.AddAccessRule(new PipeAccessRule(User, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        rules.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        rules.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 64 * 1024, 64 * 1024, rules);
    }

    public bool IsOn(NamedPipeServerStream pipe) => GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint id) && id == Id;

    public void Dispose()
    {
        _token.Dispose();
        _process.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle token, uint access, IntPtr attributes, int level, int type, out SafeAccessTokenHandle copy);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint id);
}
