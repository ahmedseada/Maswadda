using System.Diagnostics;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.SystemServices;

/// <summary>Windows shell integration for launching files, URLs, and Explorer selections.</summary>
public sealed class ShellLauncherService : IShellLauncherPort
{
    private readonly ILogger<ShellLauncherService> _logger;

    public ShellLauncherService(ILogger<ShellLauncherService> logger)
    {
        _logger = logger;
    }

    public bool OpenInDefaultApp(string pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl))
        {
            return false;
        }

        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(pathOrUrl.Trim())
            {
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open '{PathOrUrl}' in default application.", pathOrUrl);
            return false;
        }
    }

    public bool RevealInExplorer(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            {
                _logger.LogWarning("Cannot reveal missing path '{FilePath}' in Explorer.", fullPath);
                return false;
            }

            using Process? process = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"")
            {
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reveal '{FilePath}' in Windows Explorer.", filePath);
            return false;
        }
    }
}
