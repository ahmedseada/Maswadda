using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Maswadda.Application.Databases;
using Maswadda.Application.Elements;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Databases;

/// <summary>
/// <see cref="IDatabasePasswordStore"/> in one file of the data folder. Each password is encrypted for the Windows user
/// (DPAPI) under a key made from the server and the user, whose names are not in the file.
/// </summary>
public sealed class DatabasePasswordStore(MaswaddaStorageOptions options, ISecretProtector protector, ILogger<DatabasePasswordStore> logger) : IDatabasePasswordStore
{
    private readonly Lock _gate = new();
    private readonly string _path = Path.Combine(options.DataDirectory, "database-passwords.json");

    public bool Has(DatabaseConnection connection)
    {
        lock (_gate)
        {
            return Read().ContainsKey(KeyOf(connection));
        }
    }

    public string? Get(DatabaseConnection connection)
    {
        string? stored;
        lock (_gate)
        {
            stored = Read().GetValueOrDefault(KeyOf(connection));
        }

        try
        {
            return stored is null ? null : protector.Unprotect(stored);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException or ArgumentException)
        {
            // Another Windows account or computer encrypted it: the card asks for the password again.
            logger.LogWarning("A stored database password could not be decrypted for this Windows account.");
            return null;
        }
    }

    public void Save(DatabaseConnection connection, string? password)
    {
        lock (_gate)
        {
            Dictionary<string, string> all = Read();
            if (string.IsNullOrEmpty(password))
            {
                if (!all.Remove(KeyOf(connection)))
                {
                    return;
                }
            }
            else
            {
                all[KeyOf(connection)] = protector.Protect(password);
            }

            Directory.CreateDirectory(options.DataDirectory);
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private Dictionary<string, string> Read()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? [] : [];
        }
        catch (JsonException)
        {
            logger.LogWarning("The file with the database passwords is damaged; they have to be typed again.");
            return [];
        }
    }

    private static string KeyOf(DatabaseConnection connection) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{connection.Kind}\n{connection.Server.Trim().ToUpperInvariant()}\n{connection.User}")));
}
