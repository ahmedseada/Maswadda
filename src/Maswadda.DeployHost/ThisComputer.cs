using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Maswadda.Application.Deploy;
using Microsoft.Win32;

namespace Maswadda.DeployHost;

/// <summary>Windows' own system variables and the services of IIS.</summary>
internal sealed partial class ThisComputer : IComputer
{
    private const string Variables = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string Activation = "WAS";
    private const string Web = "W3SVC";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(120);

    public SystemVariable? Read(string name)
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(Variables);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value ? new SystemVariable(value, key.GetValueKind(name) == RegistryValueKind.ExpandString) : null;
    }

    public void Write(string name, SystemVariable? variable)
    {
        using (RegistryKey key = Registry.LocalMachine.OpenSubKey(Variables, writable: true) ?? throw new DeployException("Windows' system variables can't be opened."))
        {
            if (variable is null)
            {
                key.DeleteValue(name, throwOnMissingValue: false);
            }
            else
            {
                key.SetValue(name, variable.Value, variable.IsExpanded ? RegistryValueKind.ExpandString : RegistryValueKind.String);
            }
        }

        // So that programs started from now on have it, as after a change in Windows' own window.
        _ = SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "Environment", 2, 1000, out _);
    }

    public void RestartIis()
    {
        List<ServiceController> ran = [];
        try
        {
            using var activation = new ServiceController(Activation);
            Collect(activation, ran);
            foreach (ServiceController service in ran)
            {
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, Patience);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            throw new DeployException("IIS could not be stopped. Restart it in Windows' Services, or restart this computer.", ex);
        }
        finally
        {
            StartAgain(ran);
        }
    }

    public DateTimeOffset? IisStart()
    {
        try
        {
            using var activation = new ServiceController(Activation);
            var status = default(ServiceStatus);
            if (!QueryServiceStatusEx(activation.ServiceHandle, 0, ref status, Marshal.SizeOf<ServiceStatus>(), out _) || status.Process == 0)
            {
                return null;
            }

            using var process = Process.GetProcessById(status.Process);
            return process.StartTime;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or Win32Exception)
        {
            return null;
        }
    }

    /// <summary>What needs the service comes before it, so that everything can be stopped in this order.</summary>
    private static void Collect(ServiceController service, List<ServiceController> all)
    {
        foreach (ServiceController needs in service.DependentServices)
        {
            Collect(needs, all);
        }

        if (service.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending) && !all.Any(s => Names.Same(s.ServiceName, service.ServiceName)))
        {
            all.Add(new ServiceController(service.ServiceName));
        }
    }

    private static void StartAgain(List<ServiceController> ran)
    {
        List<string> left = [];
        foreach (ServiceController service in Enumerable.Reverse(ran))
        {
            using (service)
            {
                try
                {
                    service.Refresh();
                    if (service.Status == ServiceControllerStatus.Stopped)
                    {
                        service.Start();
                    }

                    service.WaitForStatus(ServiceControllerStatus.Running, Patience);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException)
                {
                    left.Add(service.ServiceName);
                }
            }
        }

        if (left.Contains(Web) || left.Contains(Activation))
        {
            throw new DeployException($"IIS did not start again ({string.Join(", ", left)}). Start it in Windows' Services.");
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(SafeHandle service, int level, ref ServiceStatus status, int size, out int needed);

    /// <summary>SERVICE_STATUS_PROCESS.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public int Type;
        public int State;
        public int Accepts;
        public int ExitCode;
        public int OwnExitCode;
        public int CheckPoint;
        public int WaitHint;
        public int Process;
        public int Flags;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint milliseconds, out IntPtr result);
}
