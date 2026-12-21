namespace Maswadda.Infrastructure.Configuration;

/// <summary>Filesystem and SQLite storage configuration for Maswadda.</summary>
public sealed class MaswaddaStorageOptions
{
    public string DataDirectory { get; set; } = Path.Combine(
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
