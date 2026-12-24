using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;

namespace Maswadda.Application.StagedWriting;

/// <summary>
/// A temporary project around a task's own code, used as the staged writer's target when no project folder is linked.
/// It lives in an empty <see cref="IIsolatedWorkspace"/> (marked, locked and removed by the shared workspace code), so
/// disposing it only ever deletes the folder the app made, and startup cleanup removes one left by a crash.
/// </summary>
public sealed class SnippetDraftFolder : IAsyncDisposable
{
    /// <summary>Folder of the project inside the workspace (its name is what prompts and reports show).</summary>
    public const string FolderName = "draft";

    private readonly IIsolatedWorkspace _workspace;

    private SnippetDraftFolder(IIsolatedWorkspace workspace, CodeSnippet snippet, string? note)
    {
        _workspace = workspace;
        Path = System.IO.Path.Combine(workspace.RootPath, FolderName);
        Language = snippet.Language;
        SourceCardId = snippet.SourceCardId;
        Note = note;
    }

    public string Path { get; }

    /// <summary>The code's language id, e.g. "python".</summary>
    public string Language { get; }

    /// <summary>"C#", "Python" …</summary>
    public string LanguageName => DisplayName(Language);

    /// <summary>The card the code came from, when it came from one.</summary>
    public Guid? SourceCardId { get; }

    /// <summary>What to know about this draft (for example code that can only be tested as a whole); null for nothing.</summary>
    public string? Note { get; }

    public bool IsAt(string? folder)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(folder)
                && string.Equals(System.IO.Path.GetFullPath(folder.Trim().Trim('"')).TrimEnd('\\', '/'), Path, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public ValueTask DisposeAsync() => _workspace.DisposeAsync();

    /// <summary>Makes a draft for the first piece of code that can have one, or says why there is none.</summary>
    /// <param name="forTests">Also make the code reachable from a separate test file.</param>
    public static async Task<(SnippetDraftFolder? Draft, string? Problem)> CreateAsync(
        IIsolatedWorkspaceFactory workspaces, IReadOnlyList<CodeSnippet> snippets, bool forTests, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(snippets);
        List<CodeSnippet> withCode = snippets.Where(s => !string.IsNullOrWhiteSpace(s.Code)).ToList();
        if (withCode.Count == 0)
        {
            return (null, "This task has no code to put in a draft folder. Choose a project folder.");
        }

        CodeSnippet? snippet = withCode.FirstOrDefault(s => SnippetProjectScaffolder.EcosystemOf(s.Language) != ValidationEcosystem.Unknown);
        if (snippet is null)
        {
            return (null, WhyNoDraft(withCode[0].Language));
        }

        if (SnippetDraftFiles.Build(snippet, forTests, out string? note) is not { } files)
        {
            return (null, note);
        }

        if (withCode.Count > 1)
        {
            note = $"Only \"{snippet.Title ?? "the first piece of code"}\" is in the draft; the task has {withCode.Count} pieces of code. {note}".TrimEnd();
        }

        IIsolatedWorkspace workspace = await workspaces.CreateEmptyAsync("draft", ct).ConfigureAwait(false);
        try
        {
            foreach ((string path, string content) in files)
            {
                await workspace.WriteFileAsync(FolderName + "/" + path, content, ct).ConfigureAwait(false);
            }

            return (new SnippetDraftFolder(workspace, snippet, note), null);
        }
        catch
        {
            await workspace.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public static string DisplayName(string? language) => CodeLanguageDetector.Normalize(language) switch
    {
        "csharp" => "C#",
        "python" => "Python",
        "javascript" => "JavaScript",
        "typescript" => "TypeScript",
        "rust" => "Rust",
        "go" or "golang" => "Go",
        CodeLanguageDetector.PlainText => "plain text",
        var other => other
    };

    private static string WhyNoDraft(string? language) => CodeLanguageDetector.Normalize(language) == "typescript"
        ? "TypeScript needs a project with its own compiler and packages (package.json), so Maswadda can't make a draft folder for it. Choose the project folder."
        : $"Maswadda can't make a draft folder for {DisplayName(language)} code. It can for C#, Python, JavaScript, Rust and Go; for anything else, choose a project folder.";
}

/// <summary>
/// The files of a draft: <see cref="SnippetProjectScaffolder"/>'s project plus what a separate test file needs to run
/// and to reach the code. Changes to the code itself are made in the draft only, never on the card.
/// </summary>
public static partial class SnippetDraftFiles
{
    public static IReadOnlyDictionary<string, string>? Build(CodeSnippet snippet, bool forTests, out string? note)
    {
        ArgumentNullException.ThrowIfNull(snippet);
        note = null;
        SnippetProject? project = SnippetProjectScaffolder.Create(snippet.Language, snippet.Code, null, out string? problem);
        if (project is null)
        {
            note = problem;
            return null;
        }

        var files = new Dictionary<string, string>(project.Files);
        switch (project.Detection.Ecosystem)
        {
            case ValidationEcosystem.DotNet:
                if (forTests && !CSharpHasTypes(project))
                {
                    if (WrapFunctions(snippet.Code) is { } wrapped)
                    {
                        files["Snippet.cs"] = wrapped;
                        files["Snippet.csproj"] = files["Snippet.csproj"].Replace("<OutputType>Exe<", "<OutputType>Library<", StringComparison.Ordinal);
                    }
                    else if (project.LineOffset == 0)
                    {
                        note = "This code is a program without a class or method around it, so a test can only run it as a whole. Put it in a method to test its parts.";
                    }
                }

                // Tests may use code that is not public; the code's own project must not compile the test project's files.
                files["Snippet.csproj"] = files["Snippet.csproj"].Replace("</Project>",
                    "  <ItemGroup>\n    <InternalsVisibleTo Include=\"Snippet.Tests\" />\n  </ItemGroup>\n</Project>", StringComparison.Ordinal);
                files["Directory.Build.props"] =
                    "<Project>\n  <PropertyGroup>\n    <DefaultItemExcludes>$(DefaultItemExcludes);tests/**</DefaultItemExcludes>\n  </PropertyGroup>\n</Project>\n";
                break;

            case ValidationEcosystem.Python when !project.Detection.HasTests:
                // unittest comes with Python, so a draft needs no pytest install.
                files["pyproject.toml"] = "[project]\nname = \"snippet\"\nversion = \"0.0.0\"\n\n" + PythonTestRunner.UnittestMarker + "\n";
                break;

            case ValidationEcosystem.Node:
                files["package.json"] = "{\n  \"name\": \"snippet\",\n  \"private\": true,\n  \"scripts\": { \"test\": \"node --test\" }\n}\n";
                if (forTests && !project.Detection.HasTests)
                {
                    files[project.SnippetRelativePath] = ExportJavaScript(files[project.SnippetRelativePath], project.SnippetRelativePath.EndsWith(".mjs", StringComparison.Ordinal));
                }

                break;

            case ValidationEcosystem.Rust when forTests:
                // Integration tests (tests/*.rs) can only use a library crate's public items.
                files.Remove(project.SnippetRelativePath);
                files["src/lib.rs"] = RustItem().Replace(RustRestrictedPub().Replace(project.Files[project.SnippetRelativePath], "pub "), "pub ");
                break;
        }

        return files;
    }

    private static bool CSharpHasTypes(SnippetProject project) =>
        project.LineOffset == 0 && !project.Files["Snippet.csproj"].Contains("<OutputType>Exe<", StringComparison.Ordinal);

    /// <summary>Loose C# methods inside a class, made reachable for tests; null when the code has other top-level statements.</summary>
    private static string? WrapFunctions(string code)
    {
        var usings = new StringBuilder();
        var members = new StringBuilder();
        int depth = 0;
        bool found = false;
        foreach (string line in code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string text = line.Trim();
            if (!found && depth == 0 && text.StartsWith("using ", StringComparison.Ordinal) && text.EndsWith(';') && !text.StartsWith("using var ", StringComparison.Ordinal))
            {
                usings.Append(line).Append('\n');
                continue;
            }

            string output = line;
            if (depth == 0 && text.Length > 0 && !IsCSharpFiller(text))
            {
                Match method = CSharpMethod().Match(line);
                if (method.Success && !CSharpStatement().IsMatch(text))
                {
                    found = true;
                    string modifiers = method.Groups["mods"].Value.Replace("private ", string.Empty, StringComparison.Ordinal);
                    bool visible = modifiers.Contains("public ", StringComparison.Ordinal) || modifiers.Contains("internal ", StringComparison.Ordinal);
                    output = (visible ? string.Empty : "internal ") + modifiers + line[(method.Groups["mods"].Index + method.Groups["mods"].Length)..];
                }
                else if (!CSharpMember().IsMatch(line))
                {
                    return null;
                }
            }

            depth = Math.Max(0, depth + text.Count(c => c is '{' or '(') - text.Count(c => c is '}' or ')'));
            members.Append(output).Append('\n');
        }

        return found ? usings + "public partial class Snippet\n{\n" + members + "}\n" : null;
    }

    private static bool IsCSharpFiller(string text) =>
        text[0] is '{' or '}' or '[' or '/' or '*' or ')' || text.StartsWith("=>", StringComparison.Ordinal) || text.StartsWith("where ", StringComparison.Ordinal);

    /// <summary>Adds an export line below the code when it has none (lines above keep their numbers).</summary>
    private static string ExportJavaScript(string code, bool isModule)
    {
        if (isModule ? JsExport().IsMatch(code) : code.Contains("module.exports", StringComparison.Ordinal) || JsExportsProperty().IsMatch(code))
        {
            return code;
        }

        List<string> names = JsDeclaration().Matches(code).Select(m => m.Groups["name"].Value).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            return code;
        }

        string list = "{ " + string.Join(", ", names) + " }";
        return code.TrimEnd() + "\n\n// Added by Maswadda in this draft only, so tests can load the code.\n" + (isModule ? "export " : "module.exports = ") + list + ";\n";
    }

    [GeneratedRegex(@"^\s*(?<mods>(?:(?:public|private|protected|internal|static|async|unsafe)\s+)*)(?!new\b|return\b)[\w.]+(?:<[^()=;]*>)?(?:\[\])*\??\s+\w+\s*(?:<[^>()]*>)?\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex CSharpMethod();

    [GeneratedRegex(@"^(?:if|for|foreach|while|do|switch|try|using|lock|await|return|throw|var|new|else|yield|goto|checked|fixed)\b", RegexOptions.CultureInvariant)]
    private static partial Regex CSharpStatement();

    [GeneratedRegex(@"^\s*(?:public|private|protected|internal|static|readonly)\s+[\w<]", RegexOptions.CultureInvariant)]
    private static partial Regex CSharpMember();

    [GeneratedRegex(@"^export\s", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex JsExport();

    [GeneratedRegex(@"^(?:module\.)?exports\.\w+\s*=", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex JsExportsProperty();

    [GeneratedRegex(@"^(?:(?:async\s+)?function\s*\*?\s*|class\s+|(?:const|let|var)\s+)(?<name>[A-Za-z_$][\w$]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex JsDeclaration();

    [GeneratedRegex(@"^pub\s*\([^)\n]*\)\s*", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RustRestrictedPub();

    [GeneratedRegex(@"^(?=(?:(?:async|const|unsafe)\s+)*(?:fn|struct|enum|trait|type|mod|static|const|union)\s+\w)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RustItem();
}
