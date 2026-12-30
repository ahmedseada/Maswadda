using System.Reflection;
using System.Security.Cryptography;
using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// The folder of the administrator helper, beside Maswadda, and the hash of every file that belongs in it, from when Maswadda was
/// built. The helper gets administrator rights, so nothing may be in it that this Maswadda does not know.
/// </summary>
public sealed record HelperFolder(string Folder, IReadOnlyDictionary<string, string> Hashes)
{
    public const string Name = "DeployHost";
    public const string Program = "Maswadda.DeployHost.exe";
    private const string Key = "DeployHost:";

    /// <param name="app">The program, whose build wrote the hashes into it (Maswadda.App.csproj).</param>
    public static HelperFolder Of(Assembly app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return new HelperFolder(
            Path.Combine(AppContext.BaseDirectory, Name),
            app.GetCustomAttributes<AssemblyMetadataAttribute>().Where(a => a.Key.StartsWith(Key, StringComparison.Ordinal) && a.Value is not null)
                .ToDictionary(a => a.Key[Key.Length..], a => a.Value!, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Checks the folder, and keeps its files from being changed, renamed or deleted until the result is disposed.</summary>
    internal IDisposable Hold()
    {
        var held = new Held();
        try
        {
            if (!Hashes.ContainsKey(Program) || !Directory.Exists(Folder))
            {
                throw new DeployException("The helper program for IIS is not beside Maswadda.");
            }

            foreach (string file in Hashes.Keys)
            {
                held.Files.Add(new FileStream(Path.Combine(Folder, file), FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None));
            }

            // Also nothing more: Windows takes some libraries from the folder of a program first.
            bool isAsBuilt = Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories).All(f => Hashes.ContainsKey(Path.GetRelativePath(Folder, f)))
                && Hashes.Values.Zip(held.Files).All(p => string.Equals(p.First, Convert.ToHexString(SHA256.HashData(p.Second)), StringComparison.OrdinalIgnoreCase));
            return isAsBuilt ? held : throw new DeployException("The helper program for IIS was changed since this Maswadda was built, so it is not started. Install or build Maswadda again.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            held.Dispose();
            throw new DeployException("The files of the helper program for IIS cannot be read.", ex);
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    private sealed class Held : IDisposable
    {
        public List<FileStream> Files { get; } = [];

        public void Dispose() => Files.ForEach(f => f.Dispose());
    }
}
