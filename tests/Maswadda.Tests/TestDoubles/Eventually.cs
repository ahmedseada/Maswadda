using Xunit;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Waits for what the app does in the background after a command.</summary>
public static class Eventually
{
    public static async Task TrueAsync(Func<bool> isSo)
    {
        for (int i = 0; i < 400 && !isSo(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(isSo());
    }

    /// <summary>A file that is written completely.</summary>
    public static Task WrittenAsync(string path) => TrueAsync(() =>
    {
        try
        {
            using FileStream file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return file.Length > 0;
        }
        catch (IOException)
        {
            return false;
        }
    });
}
