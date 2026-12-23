using System.Runtime.CompilerServices;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Files of the repository (sources, recorded fixtures), found from this file's compile-time path, so tests work with any output folder.</summary>
public static class RepoPaths
{
    public static string File(string relative) => Path.Combine(Root(), relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>A recorded fixture under tests/Maswadda.Tests/Fixtures.</summary>
    public static string Fixture(string relative) => File("tests/Maswadda.Tests/Fixtures/" + relative);

    private static string Root([CallerFilePath] string thisFile = "")
    {
        DirectoryInfo? dir = new FileInfo(thisFile).Directory;
        while (dir is not null && !System.IO.File.Exists(Path.Combine(dir.FullName, "Maswadda.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
