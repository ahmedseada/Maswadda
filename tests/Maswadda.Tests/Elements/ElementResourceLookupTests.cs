using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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

    /// <summary>
    /// A key defined in one control's Resources is not visible to a template beside that control. The miss only shows when
    /// the template is first used, e.g. on opening a popup.
    /// </summary>
    [Fact]
    public void EveryStaticResourceInTheApp_IsDefinedWhereItsUserCanSeeIt()
    {
        string app = Path.Combine(RepoRoot(), "src", "Maswadda.App");
        List<(string File, XElement Root)> screens = Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Select(f => (File: Path.GetRelativePath(app, f), Root: XDocument.Load(f).Root!))
            .Where(s => !s.File.StartsWith("bin", StringComparison.Ordinal) && !s.File.StartsWith("obj", StringComparison.Ordinal))
            .ToList();
        HashSet<string> shared = screens
            .Where(s => s.Root.Name.LocalName is "ResourceDictionary" or "Application")
            .SelectMany(s => KeysUnder(s.Root))
            .ToHashSet(StringComparer.Ordinal);

        var problems = new List<string>();
        foreach ((string file, XElement root) in screens)
        {
            Check(file, root, shared, problems);
        }

        Assert.True(problems.Count == 0, "StaticResource keys out of reach:\n" + string.Join('\n', problems));

        static void Check(string file, XElement element, HashSet<string> visible, List<string> problems)
        {
            List<string> own = element.Elements().Where(e => e.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal)).SelectMany(KeysUnder).ToList();
            if (own.Count > 0)
            {
                visible = [.. visible, .. own];
            }

            problems.AddRange(element.Attributes()
                .SelectMany(a => StaticResourceUse().Matches(a.Value))
                .Select(m => m.Groups["key"].Value)
                .Where(key => !visible.Contains(key))
                .Select(key => $"{file}: StaticResource {key} on <{element.Name.LocalName}>"));
            foreach (XElement child in element.Elements())
            {
                Check(file, child, visible, problems);
            }
        }
    }

    private static IEnumerable<string> KeysUnder(XElement element) =>
        element.Descendants().Select(e => e.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value).OfType<string>();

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
