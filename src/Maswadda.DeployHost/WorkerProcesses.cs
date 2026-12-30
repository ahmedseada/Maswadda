using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Maswadda.DeployHost;

/// <summary>What Windows itself says about a worker process of IIS.</summary>
internal static class WorkerProcesses
{
    private const uint TokenQuery = 0x8;

    /// <summary>Lets the helper look at processes of other accounts, as administrators may.</summary>
    public static void Prepare()
    {
        try
        {
            Process.EnterDebugMode();
        }
        catch (Win32Exception)
        {
            // Without it the account of a process may stay unknown, which is allowed for.
        }
    }

    /// <returns>Null when there is no such process any more.</returns>
    public static Worker? Find(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return process.HasExited ? null : new Worker(id, new DateTimeOffset(process.StartTime), UserOf(process));
        }
        catch (Win32Exception)
        {
            return new Worker(id, default, null); // it is there, but Windows does not let us look: never taken for ended
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static SecurityIdentifier? UserOf(Process process)
    {
        if (!OpenProcessToken(process.SafeHandle, TokenQuery, out SafeAccessTokenHandle token))
        {
            token.Dispose();
            return null;
        }

        using (token)
        {
            // Read from this handle: a WindowsIdentity would make a copy, which needs more rights than looking.
            byte[] user = new byte[256];
            return GetTokenInformation(token, 1, user, user.Length, out _) ? SidIn(user) : null;
        }
    }

    /// <summary>TOKEN_USER begins with a pointer to the SID, which lies behind it in the same bytes.</summary>
    private static SecurityIdentifier SidIn(byte[] user) => new(user, IntPtr.Size * 2);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, [Out] byte[] information, int length, out int needed);
}
