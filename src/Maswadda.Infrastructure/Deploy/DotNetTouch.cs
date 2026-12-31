using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// Follows the references of a .NET project, and looks for whatever makes a shared build differ from one of its own. Conditions are not
/// looked into, so it finds rather too much than too little.
/// </summary>
internal sealed partial class DotNetTouch(PublishPlan plan, PublishWay way, CancellationToken ct)
{
    private const int MostFiles = 2_000;
    private const string Plain = "Microsoft.NET.Sdk";

    private static readonly HashSet<string> Sdks = new(StringComparer.OrdinalIgnoreCase) { Plain, "Microsoft.NET.Sdk.Web", "Microsoft.NET.Sdk.Razor", "Microsoft.NET.Sdk.Worker" };

    /// <summary>With one of these a project writes somewhere else than into its own folder, or can.</summary>
    private static readonly HashSet<string> Outputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "OutputPath", "BaseOutputPath", "OutDir", "IntermediateOutputPath", "BaseIntermediateOutputPath", "MSBuildProjectExtensionsPath", "PublishDir", "RestoreOutputPath"
    };

    private static readonly HashSet<string> PlainOnReferences = new(StringComparer.OrdinalIgnoreCase) { "Include", "Condition", "Label", "Private", "PrivateAssets", "IncludeAssets", "ExcludeAssets", "Name", "Project", "Package", "Aliases" };

    private readonly List<TouchedLibrary> _libraries = [];
    private readonly HashSet<string> _reads = new(StringComparer.OrdinalIgnoreCase);
    private bool _isAlone;
    private bool _isWide;
    private int _files;

    public PublishTouch Read()
    {
        List<string> own = [];
        var left = new Queue<string>([plan.Project]);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase) { plan.Project };
        while (left.TryDequeue(out string? project))
        {
            ct.ThrowIfCancellationRequested();
            var one = new Evaluated(project);
            ReadProject(one);
            if (project == plan.Project)
            {
                own.AddRange(one.Folders);
                _isAlone |= one.Properties.ContainsKey("TargetFrameworks");
            }
            else
            {
                _libraries.Add(new TouchedLibrary(Path.GetFileNameWithoutExtension(project), project, one.Folders, one.Sdk != Plain));
            }

            foreach (string reference in one.References.Where(seen.Add))
            {
                left.Enqueue(reference);
            }
        }

        // MSBuild takes this file only for the project that it was started with.
        _isAlone |= Above(plan.Folder, "Directory.Build.rsp") is not null;
        if (_isWide)
        {
            own.Add(PublishTouch.RepositoryOf(plan.Folder));
        }

        return new PublishTouch(plan.Name, own, _libraries, [.. _reads])
        {
            Project = plan.Project,
            Configuration = way.Environment,
            // global.json chooses the SDK. A restore for another configuration writes the same project.assets.json, so that one waits.
            Together = _isAlone || _isWide ? null : $"{Above(plan.Folder, "global.json")}|{way.Environment}".ToUpperInvariant()
        };
    }

    /// <summary>The nearest file with this name, also past the repository, as .NET and MSBuild look for it.</summary>
    private static string? Above(string? folder, string name)
    {
        for (; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (File.Exists(Path.Combine(folder, name)))
            {
                return Path.Combine(folder, name);
            }
        }

        return null;
    }

    /// <summary>One project with the few properties that paths are made of.</summary>
    private sealed class Evaluated(string file)
    {
        public string File { get; } = file;

        public string Folder { get; } = Path.GetDirectoryName(file)!;

        public string Sdk { get; set; } = string.Empty;

        public List<string> Folders { get; } = [Path.GetDirectoryName(file)!];

        public List<string> References { get; } = [];

        /// <summary>Null for one with several values.</summary>
        public Dictionary<string, string?> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Seen { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private void ReadProject(Evaluated project)
    {
        // The order of MSBuild: what is before the project, the project, what is after it.
        string? before = Above(project.Folder, "Directory.Build.props");
        ReadFile(project, before);
        ReadFile(project, project.File);
        ReadFile(project, project.File + ".user");
        ReadFile(project, Above(project.Folder, "Directory.Build.targets"));

        string? artifacts = project.Properties.GetValueOrDefault("ArtifactsPath");
        if (artifacts is null && project.Properties.ContainsKey("ArtifactsPath"))
        {
            _isWide = true;
        }
        else if (artifacts is null && project.Properties.TryGetValue("UseArtifactsOutput", out string? uses) && !PublishTouch.IsSame(uses, "false"))
        {
            artifacts = Path.Combine(before is null ? project.Folder : Path.GetDirectoryName(before)!, "artifacts");
        }

        if (artifacts is { Length: > 0 })
        {
            string name = Path.GetFileNameWithoutExtension(project.File), at = Path.GetFullPath(artifacts, project.Folder);
            project.Folders.AddRange([Path.Combine(at, "bin", name), Path.Combine(at, "obj", name)]);
        }
    }

    private void ReadFile(Evaluated project, string? file)
    {
        if (file is null || !File.Exists(file) || !project.Seen.Add(file))
        {
            return;
        }

        if (++_files > MostFiles || Xml(file) is not { } root)
        {
            (_isAlone, _isWide) = (true, true);
            return;
        }

        if (file == project.File)
        {
            project.Sdk = root.Attribute("Sdk")?.Value.Split('/')[0].Trim() ?? string.Empty;
            _isAlone |= !Sdks.Contains(project.Sdk);
            _isWide |= project.Sdk.Length == 0 || Path.GetExtension(file).ToUpperInvariant() is not (".CSPROJ" or ".FSPROJ" or ".VBPROJ");
        }

        foreach (XElement element in root.Descendants())
        {
            ReadElement(project, file, element);
        }
    }

    private void ReadElement(Evaluated project, string file, XElement element)
    {
        string name = element.Name.LocalName;
        string? include = element.Attribute("Include")?.Value;
        switch (name)
        {
            case "Exec":
                (_isAlone, _isWide) = (true, true); // a program can write anywhere
                return;
            case "Target" or "UsingTask" or "Sdk":
                _isAlone = true; // in a shared build it runs at another time, and does not know the folder of the publish
                return;
            case "Import":
                ReadImport(project, file, element);
                return;
            case "ProjectReference":
                _isAlone |= include is not null && element.Attributes().Select(a => a.Name.LocalName).Concat(element.Elements().Select(e => e.Name.LocalName)).Any(n => !PlainOnReferences.Contains(n));
                foreach (string path in Parts(include))
                {
                    if (PathOf(project, file, path) is not { } reference)
                    {
                        (_isAlone, _isWide) = (true, true);
                    }
                    else if (File.Exists(reference))
                    {
                        project.References.Add(reference);
                    }
                }

                return;
            case "HintPath":
                AddRead(project, file, element.Value);
                return;
            case "Content" or "None" or "EmbeddedResource":
                foreach (string path in Parts(include).Where(p => p.Contains("..", StringComparison.Ordinal) || p.Contains("$(", StringComparison.Ordinal) || Path.IsPathRooted(p)))
                {
                    AddRead(project, file, path);
                }

                return;
        }

        if (element.Parent?.Name.LocalName == "PropertyGroup")
        {
            _isWide |= Outputs.Contains(name);
            _isAlone |= name.Equals("PublishAot", StringComparison.OrdinalIgnoreCase) && !PublishTouch.IsSame(element.Value.Trim(), "false");
            string? value = Fill(project, file, element.Value.Trim());
            project.Properties[name] = project.Properties.TryGetValue(name, out string? earlier) && earlier != value ? null : value;
        }
    }

    private void ReadImport(Evaluated project, string file, XElement import)
    {
        string path = import.Attribute("Project")?.Value ?? string.Empty;
        if (import.Attribute("Sdk") is not null)
        {
            _isAlone = true;
        }
        else if (FileAbove().Match(path) is { Success: true } above)
        {
            ReadFile(project, Above(Path.GetDirectoryName(Path.GetDirectoryName(file)), above.Groups["name"].Value));
        }
        else if (PathOf(project, file, path, isImport: true) is { } imported)
        {
            ReadFile(project, imported);
        }
        else
        {
            (_isAlone, _isWide) = (true, true);
        }
    }

    /// <summary>The place that files are taken from, up to the first name with a * in it.</summary>
    private void AddRead(Evaluated project, string file, string path)
    {
        string[] parts = path.Trim().Split('\\', '/');
        int stars = Array.FindIndex(parts, p => p.Contains('*', StringComparison.Ordinal) || p.Contains('?', StringComparison.Ordinal));
        if (PathOf(project, file, string.Join('\\', stars < 0 ? parts : parts[..stars])) is not { } full)
        {
            _isWide = true;
        }
        else if (!PublishTouch.IsIn(full, project.Folder))
        {
            _reads.Add(Path.TrimEndingDirectorySeparator(full));
        }
    }

    private static string[] Parts(string? list) => (list ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Null when it needs something that only MSBuild knows. Items are relative to the project, imports to the file that names them.</summary>
    private static string? PathOf(Evaluated project, string file, string path, bool isImport = false)
    {
        try
        {
            return Fill(project, file, path) is { Length: > 0 } filled && filled.IndexOfAny(['*', '?', '%', '@']) < 0 ? Path.GetFullPath(filled, isImport ? Path.GetDirectoryName(file)! : project.Folder) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    private static string? Fill(Evaluated project, string file, string text)
    {
        bool isKnown = true;
        string filled = Property().Replace(text, m =>
        {
            string name = m.Groups["name"].Value;
            string? value = name.ToUpperInvariant() switch
            {
                "MSBUILDTHISFILEDIRECTORY" => Path.GetDirectoryName(file) + "\\",
                "MSBUILDPROJECTDIRECTORY" => project.Folder,
                "PROJECTDIR" => project.Folder + "\\",
                "MSBUILDPROJECTNAME" => Path.GetFileNameWithoutExtension(project.File),
                _ => project.Properties.GetValueOrDefault(name)
            };
            isKnown &= value is not null;
            return value ?? string.Empty;
        });
        return isKnown && !filled.Contains("$(", StringComparison.Ordinal) ? filled : null;
    }

    private static XElement? Xml(string file)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(PublishTouch.TextOf(file) ?? string.Empty), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XElement.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\$\((?<name>[A-Za-z_][\w\-]*)\)")]
    private static partial Regex Property();

    [GeneratedRegex(@"GetPathOfFileAbove\(\s*['""]?(?<name>[\w.\-]+)")]
    private static partial Regex FileAbove();
}
