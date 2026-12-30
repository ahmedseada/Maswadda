using System.ComponentModel;
using System.Diagnostics;

namespace Maswadda.App.AppWindows;

/// <summary>
/// An exported app with a Deploy card starts itself again as administrator, so that Windows asks once, at the start. The user can say no:
/// then the app opens as an ordinary program, and its card offers "Connect".
/// </summary>
public static class AsAdministrator
{
    /// <summary>Marks the second start, so that it can never ask in a circle.</summary>
    public const string Asked = "--asked-for-administrator";

    /// <summary>This program is one.</summary>
    public static bool IsOne => Environment.IsPrivilegedProcess;

    /// <summary>True when the program runs as administrator now, in another process, and this one can end.</summary>
    /// <param name="start">Tests put their own in place of Windows' question.</param>
    public static bool TryRestart(IReadOnlyList<string> arguments, bool? isOne = null, Func<ProcessStartInfo, bool>? start = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if ((isOne ?? IsOne) || arguments.Contains(Asked) || Environment.ProcessPath is not { } program)
        {
            return false;
        }

        // UAC is a part of the shell, and an answer in the user's words is no error of the app.
        var again = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas" };
        foreach (string argument in arguments.Append(Asked))
        {
            again.ArgumentList.Add(argument);
        }

        try
        {
            return (start ?? Start)(again);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false; // the user said no, or this Windows has no such question
        }
    }

    private static bool Start(ProcessStartInfo again)
    {
        using Process? process = Process.Start(again);
        return process is not null;
    }
}
