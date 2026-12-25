namespace Maswadda.Application.Launcher.Tools;

public enum PortProtocol
{
    Tcp,
    Udp
}

/// <summary>One line of Windows' own table: a program that listens on a port.</summary>
public sealed record ListeningPort(PortProtocol Protocol, int Port, string Address, int ProcessId);

/// <summary>A running program. The id alone is not enough, because Windows gives an id again after a program has ended.</summary>
/// <param name="Started">Null when Windows does not let Maswadda see it.</param>
public sealed record PortProgram(int Id, string Name, DateTime? Started);

/// <summary>A port and the program that uses it, on all its addresses.</summary>
public sealed record PortUse(PortProtocol Protocol, int Port, IReadOnlyList<string> Addresses, PortProgram Program);

/// <summary>What ending a program would do.</summary>
/// <param name="Children">Programs it started, which end with it.</param>
/// <param name="Refusal">Why it is not ended, or null.</param>
public sealed record EndCheck(IReadOnlyList<PortProgram> Children, string? Refusal);

/// <summary>The programs behind the ports of this computer. Every call may take a while: not for the UI thread.</summary>
public interface IListeningPortsPort
{
    IReadOnlyList<PortUse> Read();

    EndCheck Check(PortProgram program);

    /// <summary>Ends the program and what it started, when it is still the same one. Null when it has ended, else why not.</summary>
    string? End(PortProgram program);
}

/// <summary>What the Ports window never ends, and how its filter works.</summary>
public static class PortRules
{
    private static readonly HashSet<string> WindowsOwn = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "[System Process]", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "winlogon", "services",
        "lsass", "LsaIso", "svchost", "explorer", "dwm", "fontdrvhost", "sihost", "taskhostw", "spoolsv", "RuntimeBroker", "ctfmon", "logonui",
        "SearchIndexer", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "MsMpEng", "NisSrv", "SecurityHealthService", "WUDFHost",
        "vmms", "vmcompute", "wslservice"
    };

    /// <summary>Why this program is never ended, or null when it may be.</summary>
    public static string? WhyKept(PortProgram program, int ownProcessId)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (program.Id is 0 or 4)
        {
            return "Windows itself holds this port, often for a web server such as IIS. Stop that server or site instead.";
        }

        if (program.Id == ownProcessId || program.Name.StartsWith("Maswadda", StringComparison.OrdinalIgnoreCase))
        {
            return "This is Maswadda itself.";
        }

        return WindowsOwn.Contains(program.Name) ? $"{program.Name} is a part of Windows. Ending it can stop the computer from working." : null;
    }

    /// <summary>One entry for each program and port: a server that listens on IPv4 and IPv6 is one line.</summary>
    public static IReadOnlyList<PortUse> Group(IEnumerable<ListeningPort> ports, Func<int, PortProgram> programOf) =>
        [.. ports.GroupBy(p => (p.Protocol, p.Port, p.ProcessId))
            .OrderBy(g => g.Key.Port).ThenBy(g => g.Key.Protocol).ThenBy(g => g.Key.ProcessId)
            .Select(g => new PortUse(g.Key.Protocol, g.Key.Port, [.. g.Select(p => p.Address).Distinct()], programOf(g.Key.ProcessId)))];

    /// <summary>The port numbers in a filter such as "5000, 5173 node".</summary>
    public static IReadOnlyList<int> PortsIn(string? filter) =>
        [.. Words(filter).Select(w => int.TryParse(w, out int port) ? port : -1).Where(p => p is > 0 and <= ushort.MaxValue).Distinct()];

    /// <summary>Numbers are whole port numbers and one of them must fit; every other word must be in <paramref name="text"/>.</summary>
    public static bool Matches(string? filter, int port, string text)
    {
        string[] words = Words(filter);
        string[] numbers = [.. words.Where(w => w.All(char.IsAsciiDigit))];
        return (numbers.Length == 0 || numbers.Any(n => int.TryParse(n, out int number) && number == port))
            && words.Except(numbers).All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    private static string[] Words(string? filter) => (filter ?? string.Empty).Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
