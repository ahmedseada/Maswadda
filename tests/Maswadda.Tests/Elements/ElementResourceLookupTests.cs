using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// Guards the element dictionaries against a StaticResource that only resolves by luck of merge order. A key used
/// from an element dictionary must live in that file, in a dictionary it merges itself, in ElementChrome.xaml (merged
/// first) or in the app-level dictionaries (App.xaml). A miss throws inside layout on every frame, which the app's
/// dispatcher guard swallows, so the window spins at full CPU and looks frozen.
/// </summary>
public sealed partial class ElementResourceLookupTests
{
    [Fact]
    public void EveryStaticResourceInAnElementDictionary_ResolvesWithoutDependingOnMergeOrder()
    {
        string app = Path.Combine(RepoRoot(), "src", "Maswadda.App");
        var global = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in new[] { "App.xaml", Path.Combine("Elements", "ElementChrome.xaml") }
                     .Concat(Directory.GetFiles(Path.Combine(app, "Themes"), "*.xaml").Select(f => Path.GetRelativePath(app, f)))
                     .Append(Path.Combine("Settings", "SettingRowTemplates.xaml")))
        {
            global.UnionWith(KeysIn(Path.Combine(app, file)));
        }

        var problems = new List<string>();
        foreach (string file in Directory.GetFiles(Path.Combine(app, "Elements"), "*.xaml", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "ElementChrome.xaml")
            {
                continue;
            }

            string text = File.ReadAllText(file);
            var allowed = new HashSet<string>(global, StringComparer.Ordinal);
            allowed.UnionWith(KeysIn(file));
            foreach (Match merged in MergedSource().Matches(text))
            {
                string path = Path.Combine(app, merged.Groups["path"].Value.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path))
                {
                    allowed.UnionWith(KeysIn(path));
                }
            }

            foreach (Match use in StaticResourceUse().Matches(text))
            {
                string key = use.Groups["key"].Value;
                if (!allowed.Contains(key))
                {
                    problems.Add($"{Path.GetRelativePath(app, file)}: StaticResource {key}");
                }
            }
        }

        Assert.True(problems.Count == 0, "Merge-order dependent StaticResource keys:\n" + string.Join('\n', problems));
    }

    private static IEnumerable<string> KeysIn(string file) =>
        File.Exists(file) ? XKey().Matches(File.ReadAllText(file)).Select(m => m.Groups["key"].Value) : [];

    private static string RepoRoot([CallerFilePath] string thisFile = "")
    {
        string? dir = Path.GetDirectoryName(thisFile);
        while (dir is not null && !File.Exists(Path.Combine(dir, "Maswadda.slnx")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return dir ?? throw new InvalidOperationException("Repository root not found.");
    }

    [GeneratedRegex("x:Key=\"(?<key>[^\"{}]+)\"")]
    private static partial Regex XKey();

    [GeneratedRegex(@"\{StaticResource\s+(?<key>[A-Za-z0-9_.]+)\s*\}")]
    private static partial Regex StaticResourceUse();

    [GeneratedRegex(@"Source=""pack://application:,,,/Maswadda\.App;component/(?<path>[^""]+)""")]
    private static partial Regex MergedSource();
}
