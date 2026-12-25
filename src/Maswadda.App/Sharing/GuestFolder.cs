using System.IO;

namespace Maswadda.App.Sharing;

/// <summary>
/// The folder for the pictures of one visit. It goes when the visit ends; a folder left by a crash goes at the next start.
/// An open file in it tells other running copies of Maswadda that it is in use.
/// </summary>
public sealed class GuestFolder : IDisposable
{
    private const string LockName = "in-use";

    private readonly FileStream _lock;

    public GuestFolder(string dataDirectory)
    {
        DirectoryPath = Directory.CreateDirectory(Path.Combine(ParentOf(dataDirectory), Guid.NewGuid().ToString("N"))).FullName;
        _lock = new FileStream(Path.Combine(DirectoryPath, LockName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
    }

    public string DirectoryPath { get; }

    public static void DeleteLeftovers(string dataDirectory)
    {
        string parent = ParentOf(dataDirectory);
        if (!Directory.Exists(parent))
        {
            return;
        }

        foreach (string folder in Directory.EnumerateDirectories(parent))
        {
            try
            {
                string inUse = Path.Combine(folder, LockName);
                if (File.Exists(inUse))
                {
                    File.Delete(inUse); // fails while another copy holds it
                }

                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use, or it goes the next time.
            }
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
        try
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A picture is still being shown; the next start deletes it.
        }
    }

    private static string ParentOf(string dataDirectory) => Path.Combine(dataDirectory, "SharedPads");
}
