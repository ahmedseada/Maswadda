using System.Text;
using Maswadda.Application.Documents;
using Maswadda.Application.Elements;
using Maswadda.Application.TestWriting;

namespace Maswadda.Application.CodeHelp;

public enum DocsKind
{
    /// <summary>What it is, how to use it, its main parts.</summary>
    Readme = 0,

    /// <summary>Every class and method with its signature.</summary>
    Reference = 1
}

/// <summary>What to write docs about (C21).</summary>
/// <param name="Name">The card's or the project's name.</param>
/// <param name="Files">The source files; one for a Code card.</param>
/// <param name="Reading">What was read and what was left out, in the language of the page; null for a card.</param>
public sealed record DocsRequest(string Name, IReadOnlyList<DocsFile> Files, DocsKind Kind, bool InArabic, string? Reading = null)
{
    /// <summary>The code of one card; it has no path of its own.</summary>
    public static DocsRequest OfCard(string title, string code, string language, DocsKind kind, bool inArabic) =>
        new(title, [new DocsFile(string.Empty, code, DocsFile.ExtensionOf(language))], kind, inArabic);

    public static DocsRequest OfFolder(string title, SourceFiles read, DocsKind kind, bool inArabic)
    {
        ArgumentNullException.ThrowIfNull(read);
        return new DocsRequest(title, [.. read.Files.Select(f => new DocsFile(f.Label, f.Text, Path.GetExtension(f.Label)))], kind, inArabic, DocsWords.Of(inArabic).Reading(read));
    }
}

/// <summary>One source file and the names that Maswadda's parsing finds in it.</summary>
/// <param name="Path">'/'-separated, or empty for a card.</param>
public sealed record DocsFile(string Path, string Text, string Extension)
{
    private static readonly string[] Types = ["class", "interface", "record", "struct", "enum", "trait", "type"];

    /// <summary>False when Maswadda cannot find the names in this language: then only the text is known.</summary>
    public bool CanParse { get; } = SymbolFileIndex.CanParse("x" + Extension);

    public bool IsTest { get; } = Path.Length > 0 && SymbolFileIndex.IsTestFile(Path);

    /// <summary>Its types and functions in their order, each name once: a constructor has the name of its type.</summary>
    public IReadOnlyList<CodeSymbol> Symbols { get; } = !SymbolFileIndex.CanParse("x" + Extension)
        ? []
        : [.. SymbolFileIndex.ExtractSymbols("x" + Extension, Text).Where(s => s.Kind != "impl" && s.Name is not ("constructor" or "__init__")).DistinctBy(s => s.Name)];

    public static bool IsType(CodeSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return Types.Contains(symbol.Kind);
    }

    /// <summary>The file ending of a card's language; its own name for a language that is not parsed.</summary>
    public static string ExtensionOf(string language) => language switch
    {
        "csharp" => ".cs",
        "java" => ".java",
        "kotlin" => ".kt",
        "javascript" => ".js",
        "typescript" => ".ts",
        "tsx" => ".tsx",
        "python" => ".py",
        "go" => ".go",
        "rust" => ".rs",
        _ => "." + language
    };
}

/// <summary>The fixed words of the page, in English or Arabic.</summary>
public sealed class DocsWords
{
    private const int NamedFiles = 5;

    private static readonly DocsWords English = new()
    {
        What = "What it is",
        How = "How to use it",
        Parts = "Main parts",
        Page = "Classes and methods",
        Other = "Not described",
        Nothing = "(the model wrote nothing about it that fits the code)"
    };

    private static readonly DocsWords Arabic = new()
    {
        What = "ما هو",
        How = "كيف يستخدم",
        Parts = "الأجزاء الرئيسية",
        Page = "الأصناف والدوال",
        Other = "لم توصف",
        Nothing = "(لم يكتب النموذج عنه شيئا يطابق الكود)"
    };

    private DocsWords()
    {
    }

    public required string What { get; init; }
    public required string How { get; init; }
    public required string Parts { get; init; }
    public required string Page { get; init; }
    public required string Other { get; init; }
    public required string Nothing { get; init; }

    private bool IsArabic => this == Arabic;

    public static DocsWords Of(bool inArabic) => inArabic ? Arabic : English;

    /// <summary>The line that says what is certain on the page and what is not.</summary>
    public string Certainty(string model) => IsArabic
        ? $"الأسماء والتواقيع والملفات مأخوذة من الكود نفسه. أما شرح وظيفتها فهو قراءة النموذج {model} وقد يكون خاطئا."
        : $"Names, signatures and files come from the code itself. What they are for is the reading of {model} and can be wrong.";

    /// <summary>For languages without parsing.</summary>
    public string NotParsed(string languages) => IsArabic
        ? $"لا يستطيع Maswadda قراءة أسماء الأصناف والدوال في {languages}، لذلك كتب عنها من النص فقط."
        : $"Maswadda cannot read the names of classes and methods in {languages}, so this was written only from the text.";

    public string MoreFiles(int count, string named) => IsArabic ? $"ملفات أخرى ({count:N0}): {named}" : $"Other files ({count:N0}): {named}";

    /// <summary>"12 source files were read. Left out: …"</summary>
    public string Reading(SourceFiles read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var left = new List<string>();
        Add(read.ForKeys.Count, read.ForKeys, "may hold keys or passwords", "ملفات قد تكون فيها مفاتيح أو كلمات مرور");
        Add(read.NotRead.Count, read.NotRead, "empty, over 400 KB or not text", "ملفات فارغة أو أكبر من 400 كيلوبايت أو ليست نصا");
        Add(read.TooMany, [], "over the limit", "ملفات فوق الحد");
        Add(read.Others, [], "not source code", "ملفات ليست كودا");
        string all = left.Count == 0 ? (IsArabic ? "لا شيء" : "nothing") : string.Join(IsArabic ? "؛ " : "; ", left);
        return IsArabic
            ? $"عدد ملفات الكود التي قرئت: {read.Files.Count:N0}. ما ترك: {all}. مخرجات البناء والحزم ومجلدات الأدوات لا تقرأ."
            : $"Source files read: {read.Files.Count:N0}. Left out: {all}. Build output, packages and tool folders are never read.";

        void Add(int count, IReadOnlyList<string> files, string english, string arabic)
        {
            if (count > 0)
            {
                string named = files.Count == 0 ? string.Empty : $" ({string.Join(", ", files.Take(NamedFiles).Select(f => $"`{f}`"))}{(files.Count > NamedFiles ? ", …" : string.Empty)})";
                left.Add($"{(IsArabic ? arabic : english)}: {count:N0}{named}");
            }
        }
    }
}
