namespace Maswadda.Infrastructure.Configuration;

/// <summary>Filesystem and SQLite storage configuration for Maswadda.</summary>
public sealed class MaswaddaStorageOptions
{
    /// <summary>
    /// Data folder; the MASWADDA_DATA_DIR environment variable overrides it (used for isolated test launches). An exported app
    /// always uses its own folder, so it never opens the data of a Maswadda on the same PC.
    /// </summary>
    public string DataDirectory { get; set; } =
        ExportedApp.Current is { } app ? app.DataDirectory
        : Environment.GetEnvironmentVariable("MASWADDA_DATA_DIR") is { Length: > 0 } overrideDirectory
            ? overrideDirectory
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Maswadda");

    public string DatabasePath => Path.Combine(DataDirectory, DatabaseFileName);
    public string VaultDirectory => Path.Combine(DataDirectory, VaultFolderName);
    public string LogsDirectory => Path.Combine(DataDirectory, LogsFolderName);

    public string DatabaseFileName { get; set; } = "maswadda.db";
    public string VaultFolderName { get; set; } = "Vault";
    public string LogsFolderName { get; set; } = "Logs";

    public static MaswaddaStorageOptions Default => new();
}
