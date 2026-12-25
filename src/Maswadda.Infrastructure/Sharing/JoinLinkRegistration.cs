using System.Runtime.Versioning;
using Maswadda.Application.Sharing;
using Microsoft.Win32;

namespace Maswadda.Infrastructure.Sharing;

/// <inheritdoc cref="IJoinLinkRegistration"/>
[SupportedOSPlatform("windows")]
public sealed class JoinLinkRegistration : IJoinLinkRegistration
{
    private const string KeyPath = @"Software\Classes\maswadda";
    private const string CommandPath = KeyPath + @"\shell\open\command";

    private static string Command => $"\"{Environment.ProcessPath}\" \"%1\"";

    public bool IsRegistered
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(CommandPath);
            return string.Equals(key?.GetValue(null) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Register()
    {
        using RegistryKey scheme = Registry.CurrentUser.CreateSubKey(KeyPath);
        scheme.SetValue(null, "URL:Maswadda shared pad");
        scheme.SetValue("URL Protocol", string.Empty);
        using RegistryKey command = Registry.CurrentUser.CreateSubKey(CommandPath);
        command.SetValue(null, Command);
    }
}
