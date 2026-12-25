using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using Maswadda.Application.Launcher.Tools;

namespace Maswadda.Infrastructure.Launcher.Tools;

/// <summary>Reads who listens on which port from Windows' own tables (IPv4 and IPv6), and ends one of these programs.</summary>
public sealed class WindowsListeningPorts : IListeningPortsPort
{
    private const int AddressFamilyV4 = 2;
    private const int AddressFamilyV6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const int UdpTableOwnerPid = 1;
    private const int InsufficientBuffer = 122;
    private const int AccessDenied = 5;

    private const string NoRights = "Maswadda does not have the rights to end it: it runs as administrator or for another user. Stop it in the program that started it, or in Task Manager as administrator.";

    public IReadOnlyList<PortUse> Read()
    {
        List<ListeningPort> ports =
        [
            .. Parse(Table(PortProtocol.Tcp, AddressFamilyV4), PortProtocol.Tcp, isV6: false),
            .. Parse(Table(PortProtocol.Tcp, AddressFamilyV6), PortProtocol.Tcp, isV6: true),
            .. Parse(Table(PortProtocol.Udp, AddressFamilyV4), PortProtocol.Udp, isV6: false),
            .. Parse(Table(PortProtocol.Udp, AddressFamilyV6), PortProtocol.Udp, isV6: true)
        ];
        Dictionary<int, RunningProgram> running = Running();
        Dictionary<int, PortProgram> programs = ports.Select(p => p.ProcessId).Distinct()
            .ToDictionary(id => id, id => Describe(id, running.TryGetValue(id, out RunningProgram? found) ? found.Name : "Ended"));
        return PortRules.Group(ports, id => programs[id]);
    }

    public EndCheck Check(PortProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (PortRules.WhyKept(program, Environment.ProcessId) is { } kept)
        {
            return new EndCheck([], kept);
        }

        if (program.Started is null)
        {
            return new EndCheck([], NoRights);
        }

        if (IsWindowsService(program.Id))
        {
            return new EndCheck([], $"{program.Name} is a service of Windows. Stop it in the Services window instead.");
        }

        List<PortProgram> children = Children(program, Running());
        string? refusal = children.Any(c => c.Id == Environment.ProcessId) ? $"{program.Name} started Maswadda, so ending it would end Maswadda too."
            : children.FirstOrDefault(c => PortRules.WhyKept(c, Environment.ProcessId) is not null) is { } child ? $"{program.Name} started {child.Name}, which must keep running."
            : null;
        return new EndCheck(children, refusal);
    }

    public string? End(PortProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        try
        {
            using Process process = Process.GetProcessById(program.Id);

            // While this handle is open, Windows cannot give the id to another program: what is checked is what is ended.
            _ = process.SafeHandle;
            if (process.StartTime.ToUniversalTime() != program.Started || !string.Equals(process.ProcessName, program.Name, StringComparison.OrdinalIgnoreCase))
            {
                return $"{program.Name} (process {program.Id}) has already ended, and Windows gave its number to another program. Nothing was ended.";
            }

            if (Check(program).Refusal is { } refusal)
            {
                return refusal;
            }

            process.Kill(entireProcessTree: true);
            return process.WaitForExit(TimeSpan.FromSeconds(5)) ? null : $"{program.Name} (process {program.Id}) did not end within 5 seconds.";
        }
        catch (ArgumentException)
        {
            return null; // It ended by itself in the meantime.
        }
        catch (Win32Exception ex)
        {
            return ex.NativeErrorCode == AccessDenied ? NoRights : $"{program.Name} could not be ended: {ex.Message}";
        }
        catch (AggregateException)
        {
            return $"Some programs that {program.Name} started could not be ended, because Maswadda does not have the rights.";
        }
        catch (InvalidOperationException ex)
        {
            // It ended while it was looked at, or Windows refused.
            return Describe(program.Id, program.Name).Started == program.Started ? $"{program.Name} could not be ended: {ex.Message}" : null;
        }
    }

    /// <summary>The rows of a table as Windows writes it: a count, then rows of 4-byte fields; ports are in network order.</summary>
    internal static IReadOnlyList<ListeningPort> Parse(ReadOnlySpan<byte> table, PortProtocol protocol, bool isV6)
    {
        // Offsets of: row size, address, port, process id.
        (int size, int address, int port, int process) = (protocol, isV6) switch
        {
            (PortProtocol.Tcp, false) => (24, 4, 8, 20),
            (PortProtocol.Tcp, true) => (56, 0, 20, 52),
            (PortProtocol.Udp, false) => (12, 0, 4, 8),
            _ => (28, 0, 20, 24)
        };
        var ports = new List<ListeningPort>();
        if (table.Length < 4)
        {
            return ports;
        }

        int count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(table), (uint)((table.Length - 4) / size));
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> row = table.Slice(4 + (i * size), size);
            ports.Add(new ListeningPort(
                protocol,
                BinaryPrimitives.ReadUInt16BigEndian(row[port..]),
                new IPAddress(row.Slice(address, isV6 ? 16 : 4)).ToString(),
                BinaryPrimitives.ReadInt32LittleEndian(row[process..])));
        }

        return ports;
    }

    private static byte[] Table(PortProtocol protocol, int family)
    {
        int size = 0;
        int error = Fill(null, ref size);

        // The table can grow between asking for its size and reading it.
        for (int attempt = 0; attempt < 5 && error == InsufficientBuffer; attempt++)
        {
            var buffer = new byte[size += 1024];
            error = Fill(buffer, ref size);
            if (error == 0)
            {
                return buffer;
            }
        }

        return error == 0 ? [] : throw new Win32Exception(error);

        int Fill(byte[]? buffer, ref int length) => protocol == PortProtocol.Tcp
            ? GetExtendedTcpTable(buffer, ref length, false, family, TcpTableOwnerPidListener, 0)
            : GetExtendedUdpTable(buffer, ref length, false, family, UdpTableOwnerPid, 0);
    }

    private static PortProgram Describe(int id, string name)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return new PortProgram(id, name, process.StartTime.ToUniversalTime());
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return new PortProgram(id, name, null);
        }
    }

    private static bool IsWindowsService(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            return process.SessionId == 0
                && process.MainModule?.FileName.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false; // Gone, or not ours to end: ending it says so.
        }
    }

    private static List<PortProgram> Children(PortProgram root, Dictionary<int, RunningProgram> running)
    {
        ILookup<int, RunningProgram> byParent = running.Values.ToLookup(p => p.ParentId);
        var children = new List<PortProgram>();
        var waiting = new Queue<PortProgram>([root]);
        while (waiting.TryDequeue(out PortProgram? parent))
        {
            foreach (RunningProgram candidate in byParent[parent.Id])
            {
                // An older program only names the same number: its real parent ended long ago.
                PortProgram child = Describe(candidate.Id, candidate.Name);
                if (child.Started >= parent.Started && child.Id != root.Id && children.All(c => c.Id != child.Id))
                {
                    children.Add(child);
                    waiting.Enqueue(child);
                }
            }
        }

        return children;
    }

    private static Dictionary<int, RunningProgram> Running()
    {
        var running = new Dictionary<int, RunningProgram>();
        nint snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == -1)
        {
            throw new Win32Exception();
        }

        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                string name = entry.File.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? entry.File[..^4] : entry.File;
                running[(int)entry.Id] = new RunningProgram((int)entry.Id, (int)entry.ParentId, name);
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return running;
    }

    private sealed record RunningProgram(int Id, int ParentId, string Name);

    private const uint SnapshotProcesses = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public nuint DefaultHeap;
        public uint Module;
        public uint Threads;
        public uint ParentId;
        public int Priority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string File;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedTcpTable(byte[]? table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll")]
    private static extern int GetExtendedUdpTable(byte[]? table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
