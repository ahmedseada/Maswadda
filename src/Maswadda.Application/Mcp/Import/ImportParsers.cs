using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Maswadda.Application.Mcp.Import;

/// <summary>Pure parsers from each source's API answers (testable with recorded fixtures).</summary>
public static partial class ImportParsers
{
    private static readonly string[] WeightExtensions = [".safetensors", ".gguf", ".bin", ".onnx", ".pt", ".pth", ".ckpt"];
    private static readonly string[] PreferredGguf = ["q4_k_m", "q4_k_s", "q4_0", "q5_k_m", "q8_0"];

    /// <summary>Hugging Face model: /api/models/{id}?blobs=true plus README.md.</summary>
    public static ImportedDocument HuggingFaceModel(ImportSource source, string apiJson, string? readme)
    {
        JsonObject api = Parse(apiJson);
        List<ImportedFile> files = Siblings(api);
        var facts = new List<string>();
        AddFact(facts, "Task", Str(api["pipeline_tag"]));
        AddFact(facts, "Library", Str(api["library_name"]));
        AddFact(facts, "License", Str(api["cardData"]?["license"]) ?? Tag(api, "license:"));
        AddFact(facts, "Downloads", Num(api["downloads"])?.ToString("N0", CultureInfo.InvariantCulture));
        AddFact(facts, "Likes", Num(api["likes"])?.ToString("N0", CultureInfo.InvariantCulture));
        long? parameters = Num(api["safetensors"]?["total"]) ?? Num(api["gguf"]?["total"]);
        AddFact(facts, "Parameters", parameters is { } p ? FormatParameters(p) : null);
        AddFact(facts, "Updated", Str(api["lastModified"]));

        bool gguf = files.Any(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase));
        ImportedFile? chosen = gguf ? ChooseGguf(files) : null;
        long weights = gguf
            ? chosen?.SizeBytes ?? 0
            : files.Where(f => WeightExtensions.Any(e => f.Path.EndsWith(e, StringComparison.OrdinalIgnoreCase)) && !f.Path.Contains('/', StringComparison.Ordinal)).Sum(f => f.SizeBytes ?? 0);
        var model = new ModelDownloadCandidate(
            Str(api["id"]) ?? source.Id,
            parameters,
            weights > 0 ? weights : null,
            gguf ? "gguf" : files.Any(f => f.Path.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)) ? "safetensors" : "other",
            chosen?.Path);
        AddFact(facts, "Download", weights > 0 ? $"{FormatBytes(weights)}{(chosen is null ? string.Empty : $" ({chosen.Path})")}" : null);
        return new ImportedDocument(source, Str(api["id"]) ?? source.Id, facts, StripFrontMatter(readme), null, files, model);
    }

    /// <summary>Hugging Face dataset: /api/datasets/{id} plus README.md.</summary>
    public static ImportedDocument HuggingFaceDataset(ImportSource source, string apiJson, string? readme)
    {
        JsonObject api = Parse(apiJson);
        var facts = new List<string>();
        AddFact(facts, "License", Str(api["cardData"]?["license"]) ?? Tag(api, "license:"));
        AddFact(facts, "Size", Tag(api, "size_categories:"));
        AddFact(facts, "Tasks", string.Join(", ", Tags(api, "task_categories:")) is { Length: > 0 } t ? t : null);
        AddFact(facts, "Languages", string.Join(", ", Tags(api, "language:")) is { Length: > 0 } l ? l : null);
        AddFact(facts, "Downloads", Num(api["downloads"])?.ToString("N0", CultureInfo.InvariantCulture));
        return new ImportedDocument(source, Str(api["id"]) ?? source.Id, facts, StripFrontMatter(readme) ?? Str(api["description"]), null, Siblings(api), null);
    }

    /// <summary>GitHub repository: /repos/{owner}/{repo} plus its README.</summary>
    public static ImportedDocument GitHubRepository(ImportSource source, string apiJson, string? readme)
    {
        JsonObject api = Parse(apiJson);
        var facts = new List<string>();
        AddFact(facts, "About", Str(api["description"]));
        AddFact(facts, "Language", Str(api["language"]));
        AddFact(facts, "Stars", Num(api["stargazers_count"])?.ToString("N0", CultureInfo.InvariantCulture));
        AddFact(facts, "License", Str(api["license"]?["spdx_id"]));
        AddFact(facts, "Default branch", Str(api["default_branch"]));
        AddFact(facts, "Updated", Str(api["pushed_at"]));
        return new ImportedDocument(source, Str(api["full_name"]) ?? source.Id, facts, readme, null, [], null);
    }

    /// <summary>A GitHub file's raw text, as a code card in its language.</summary>
    public static ImportedDocument GitHubFile(ImportSource source, string content) =>
        new(source, $"{source.Id}/{source.FilePath}", [$"Branch or commit: {source.Ref}"], content, LanguageOf(source.FilePath ?? string.Empty), [], null);

    /// <summary>A Kaggle dataset page (public HTML: title and description meta tags; the full API needs a Kaggle key).</summary>
    public static ImportedDocument KaggleDataset(ImportSource source, string html)
    {
        string title = Meta(html, "og:title") ?? TitleTag(html) ?? source.Id;
        string? description = Meta(html, "og:description") ?? Meta(html, "description");
        var facts = new List<string>();
        AddFact(facts, "Dataset", source.Id);
        return new ImportedDocument(source, title.Replace(" | Kaggle", string.Empty, StringComparison.Ordinal).Trim(), facts, description, null, [], null);
    }

    /// <summary>An Internet Archive item: /metadata/{identifier}.</summary>
    public static ImportedDocument InternetArchiveItem(ImportSource source, string metadataJson)
    {
        JsonObject root = Parse(metadataJson);
        JsonNode? meta = root["metadata"];
        var facts = new List<string>();
        AddFact(facts, "Creator", Str(meta?["creator"]));
        AddFact(facts, "Date", Str(meta?["date"]));
        AddFact(facts, "Collection", Str(meta?["collection"]));
        AddFact(facts, "Media type", Str(meta?["mediatype"]));
        AddFact(facts, "License", Str(meta?["licenseurl"]));
        List<ImportedFile> files = root["files"] is JsonArray list
            ? [.. list.OfType<JsonObject>().Select(f => new ImportedFile(Str(f["name"]) ?? "?", Num(f["size"]))).Where(f => f.Path != "?")]
            : [];
        string? description = Str(meta?["description"]) is { } html ? HtmlToText(html) : null;
        return new ImportedDocument(source, Str(meta?["title"]) ?? source.Id, facts, description, null, files, null);
    }

    public static string? StripFrontMatter(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return null;
        }

        string text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            int end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                int next = text.IndexOf('\n', end + 4);
                text = next > 0 ? text[(next + 1)..] : string.Empty;
            }
        }

        return text.Trim();
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.##} GB"),
        >= 1L << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 20):0.#} MB"),
        >= 1L << 10 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB"),
        _ => $"{bytes} B"
    };

    public static string FormatParameters(long parameters) => parameters >= 1_000_000_000
        ? string.Create(CultureInfo.InvariantCulture, $"{parameters / 1e9:0.##}B")
        : string.Create(CultureInfo.InvariantCulture, $"{parameters / 1e6:0.#}M");

    public static string? LanguageOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" => "csharp",
        ".py" => "python",
        ".js" or ".mjs" => "javascript",
        ".ts" => "typescript",
        ".json" => "json",
        ".md" => "markdown",
        ".xml" or ".csproj" or ".xaml" => "xml",
        ".yml" or ".yaml" => "yaml",
        ".sql" => "sql",
        ".sh" => "bash",
        ".ps1" => "powershell",
        ".go" => "go",
        ".rs" => "rust",
        ".java" => "java",
        ".cpp" or ".cc" or ".h" or ".hpp" => "cpp",
        ".c" => "c",
        ".html" => "html",
        ".css" => "css",
        _ => null
    };

    private static ImportedFile? ChooseGguf(IReadOnlyList<ImportedFile> files)
    {
        List<ImportedFile> ggufs = [.. files.Where(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))];
        foreach (string marker in PreferredGguf)
        {
            if (ggufs.FirstOrDefault(f => f.Path.Contains(marker, StringComparison.OrdinalIgnoreCase)) is { } match)
            {
                return match;
            }
        }

        return ggufs.OrderBy(f => f.SizeBytes ?? long.MaxValue).FirstOrDefault();
    }

    private static List<ImportedFile> Siblings(JsonObject api) =>
        api["siblings"] is JsonArray siblings
            ? [.. siblings.OfType<JsonObject>().Select(s => new ImportedFile(Str(s["rfilename"]) ?? "?", Num(s["size"]) ?? Num(s["lfs"]?["size"]))).Where(f => f.Path != "?")]
            : [];

    private static JsonObject Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("The source answered something that is not a JSON object.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The source answered invalid JSON: {ex.Message}", ex);
        }
    }

    private static string? Str(JsonNode? node) => node switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>() is { Length: > 0 } s ? s.Trim() : null,
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString(),
        JsonArray a => string.Join(", ", a.Select(Str).Where(s => s is not null)) is { Length: > 0 } joined ? joined : null,
        _ => null
    };

    private static long? Num(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out long n) ? n
        : node is JsonValue s && s.GetValueKind() == JsonValueKind.String && long.TryParse(s.GetValue<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed
        : null;

    private static IEnumerable<string> Tags(JsonObject api, string prefix) =>
        (api["tags"] as JsonArray ?? []).Select(Str).Where(t => t is not null && t.StartsWith(prefix, StringComparison.Ordinal)).Select(t => t![prefix.Length..]);

    private static string? Tag(JsonObject api, string prefix) => Tags(api, prefix).FirstOrDefault();

    private static void AddFact(List<string> facts, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            facts.Add($"{label}: {value}");
        }
    }

    private static string? Meta(string html, string name)
    {
        foreach (Match m in MetaRegex().Matches(html))
        {
            string tag = m.Value;
            Match key = MetaKeyRegex().Match(tag);
            Match content = MetaContentRegex().Match(tag);
            if (key.Success && content.Success && key.Groups["v"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return WebUtility.HtmlDecode(content.Groups["v"].Value).Trim();
            }
        }

        return null;
    }

    private static string? TitleTag(string html) =>
        TitleRegex().Match(html) is { Success: true } m ? WebUtility.HtmlDecode(m.Groups["t"].Value).Trim() : null;

    /// <summary>The plain text of a piece of HTML.</summary>
    public static string HtmlToText(string html)
    {
        string text = BreakRegex().Replace(html, "\n");
        text = TagRegex().Replace(text, string.Empty);
        return WebUtility.HtmlDecode(text).Trim();
    }

    [GeneratedRegex(@"<meta\s[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRegex();

    [GeneratedRegex(@"(?:property|name)\s*=\s*""(?<v>[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaKeyRegex();

    [GeneratedRegex(@"content\s*=\s*""(?<v>[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaContentRegex();

    [GeneratedRegex(@"<title[^>]*>(?<t>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<\s*(br|/p|/div|/li)\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
}
