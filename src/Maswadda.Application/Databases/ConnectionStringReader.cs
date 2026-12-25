using System.Data.Common;

namespace Maswadda.Application.Databases;

/// <summary>What a pasted connection string says. The password is separate, so it can go straight to the password store.</summary>
public sealed record ConnectionStringResult(DatabaseConnection? Connection, string? Password, string Notice);

/// <summary>Reads a pasted SQL Server or SQLite connection string into the parts of the form. Messages name keys, never values.</summary>
public static class ConnectionStringReader
{
    private const int MaxLength = 4_000;

    private static readonly string[] ServerKeys = ["data source", "server", "address", "addr", "network address"];
    private static readonly string[] DatabaseKeys = ["initial catalog", "database"];
    private static readonly string[] WindowsKeys = ["integrated security", "trusted_connection"];
    private static readonly string[] UserKeys = ["user id", "uid", "user"];
    private static readonly string[] PasswordKeys = ["password", "pwd"];
    private static readonly string[] EncryptKeys = ["encrypt"];
    private static readonly string[] TrustKeys = ["trustservercertificate", "trust server certificate"];
    private static readonly string[] SignInKeys = ["authentication"];
    private static readonly string[] SqliteEndings = [".db", ".db3", ".sqlite", ".sqlite3", ".s3db"];

    public static ConnectionStringResult Read(string? text)
    {
        var parts = new DbConnectionStringBuilder();
        try
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
            {
                return Nothing();
            }

            parts.ConnectionString = text.Trim();
        }
        catch (ArgumentException)
        {
            // The exception's own text can quote a part of the string, so it is not shown.
            return Nothing();
        }

        string server = Take(parts, ServerKeys) ?? string.Empty;
        string? password = Take(parts, PasswordKeys);
        if (IsSqlite(server, parts))
        {
            return new ConnectionStringResult(new DatabaseConnection { Kind = DatabaseKind.Sqlite, FilePath = server }, null, Notice(parts, password is null ? null : "A password for a SQLite file is not supported."));
        }

        if (server.Length == 0)
        {
            return Nothing();
        }

        string user = Take(parts, UserKeys) ?? string.Empty;
        string? windows = Take(parts, WindowsKeys);
        string? signIn = Take(parts, SignInKeys);
        var connection = new DatabaseConnection
        {
            Server = server,
            Database = Take(parts, DatabaseKeys) ?? string.Empty,
            UseWindowsSignIn = windows is null ? user.Length == 0 : IsYes(windows),
            User = user,
            Encrypt = Take(parts, EncryptKeys) is not { } encrypt || !IsNo(encrypt),
            TrustServerCertificate = Take(parts, TrustKeys) is { } trust && IsYes(trust)
        };
        string? entra = signIn is not null && !signIn.Replace(" ", string.Empty, StringComparison.Ordinal).Equals("SqlPassword", StringComparison.OrdinalIgnoreCase)
            ? "Microsoft Entra sign-in is not supported here."
            : null;
        return new ConnectionStringResult(connection, connection.UseWindowsSignIn || string.IsNullOrEmpty(password) ? null : password, Notice(parts, entra));
    }

    private static ConnectionStringResult Nothing() => new(null, null, "No SQL Server or SQLite connection string was found.");

    private static string Notice(DbConnectionStringBuilder rest, string? problem)
    {
        string[] left = [.. rest.Keys.Cast<string>()];
        string ignored = left.Length == 0 ? string.Empty : $"Not used: {string.Join(", ", left)}.";
        return $"{problem} {ignored}".Trim();
    }

    private static bool IsSqlite(string source, DbConnectionStringBuilder parts) =>
        !DatabaseKeys.Any(parts.ContainsKey) && SqliteEndings.Any(e => source.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static string? Take(DbConnectionStringBuilder parts, string[] keys)
    {
        string? found = null;
        foreach (string key in keys)
        {
            if (parts.TryGetValue(key, out object? value))
            {
                found ??= value?.ToString()?.Trim();
                parts.Remove(key);
            }
        }

        return found;
    }

    private static bool IsYes(string value) => value.ToUpperInvariant() is "TRUE" or "YES" or "SSPI";

    private static bool IsNo(string value) => value.ToUpperInvariant() is "FALSE" or "NO" or "OPTIONAL";
}
