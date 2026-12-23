using System.IO;
using Microsoft.Win32;

namespace Maswadda.App.Terminal;

/// <summary>The bits of the machine shell detection looks at; faked in unit tests.</summary>
public interface IShellEnvironment
{
    bool FileExists(string path);

    string? GetEnvironmentVariable(string name);

    string GetFolderPath(Environment.SpecialFolder folder);

    /// <summary>Reads a string value, e.g. <c>ReadRegistryString(@"HKLM\SOFTWARE\GitForWindows", "InstallPath")</c>.</summary>
    string? ReadRegistryString(string keyPath, string valueName);

    /// <summary>Names of the sub keys of <paramref name="keyPath"/> (empty when the key is missing).</summary>
    IReadOnlyList<string> GetRegistrySubKeyNames(string keyPath);
}

/// <summary>The real file system, environment and registry (64-bit view first, then 32-bit).</summary>
public sealed class SystemShellEnvironment : IShellEnvironment
{
    public bool FileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string GetFolderPath(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    public string? ReadRegistryString(string keyPath, string valueName)
    {
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using RegistryKey? key = OpenKey(keyPath, view);
                if (key?.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
            catch
            {
                // Unreadable key: try the next view.
            }
        }

        return null;
    }

    public IReadOnlyList<string> GetRegistrySubKeyNames(string keyPath)
    {
        var names = new List<string>();
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using RegistryKey? key = OpenKey(keyPath, view);
                if (key is not null)
                {
                    names.AddRange(key.GetSubKeyNames().Where(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)));
                }
            }
            catch
            {
                // Unreadable key: try the next view.
            }
        }

        return names;
    }

    private static RegistryKey? OpenKey(string keyPath, RegistryView view)
    {
        int slash = keyPath.IndexOf('\\');
        if (slash <= 0)
        {
            return null;
        }

        RegistryHive hive = keyPath[..slash].ToUpperInvariant() switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            _ => throw new ArgumentException($"Unsupported registry hive in '{keyPath}'.", nameof(keyPath))
        };

        using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
        return root.OpenSubKey(keyPath[(slash + 1)..]);
    }
}
