using System.Text.RegularExpressions;
using System.Xml.Linq;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Maswadda.Tests.Architecture;

/// <summary>
/// The rule of CLAUDE.md that code can check: every AI feature is found, downloaded, loaded and run by Idrak. The lists
/// below are exact, so an entry that is no longer true must be taken out. Never add one without the owner's yes.
/// </summary>
/// <remarks>
/// Not seen here: rules written inside an adapter under a harmless name, and whether an answer really came from the model.
/// Reading the change is still needed.
/// </remarks>
[Trait("Category", "Architecture")]
public sealed partial class IdrakOnlyTests
{
    private const string Adapter = "Maswadda.Ai.Idrak";

    /// <summary>Packages that are not AI. A new one fails until someone has looked at it.</summary>
    private static readonly HashSet<string> PlainPackages =
    [
        "DiffPlex", "Markdig", "Microsoft.Data.SqlClient", "Microsoft.Data.Sqlite", "Microsoft.Extensions.DependencyInjection",
        "Microsoft.Extensions.DependencyInjection.Abstractions", "Microsoft.Extensions.Logging.Abstractions",
        "Microsoft.Web.Administration", "Microsoft.Web.WebView2", "QRCoder", "SQLitePCLRaw.lib.e_sqlite3", "Serilog", "Serilog.Extensions.Logging",
        "Serilog.Sinks.File", "System.ServiceProcess.ServiceController", "WpfMath", "XamlAnimatedGif", "YamlDotNet"
    ];

    /// <summary>Windows libraries the app calls (windows, shell, terminal, encryption, numbers as words, colour emoji, the closed box of the Test Server card). None runs a model.</summary>
    private static readonly HashSet<string> NativeLibraries = ["advapi32.dll", "crypt32.dll", "d2d1.dll", "dwrite.dll", "gdi32.dll", "icu.dll", "iphlpapi.dll", "kernel32.dll", "shell32.dll", "user32.dll", "userenv.dll"];

    /// <summary>Files that open web connections, and what for. Models are downloaded by Idrak only.</summary>
    private static readonly string[] WebFiles =
    [
        "src/Maswadda.Ai.Idrak/IdrakMcpToolHubService.cs",                // web search, handed to Idrak's WebTools
        "src/Maswadda.Ai.Idrak/Mcp/McpServiceCollectionExtensions.cs",    // the client of RemoteImportService
        "src/Maswadda.Application/Mcp/Import/RemoteImportService.cs",     // descriptions of repositories, as cards
        "src/Maswadda.DeployHost/Probe.cs",                               // asks a deployed site on this computer whether it answers
        "src/Maswadda.Infrastructure/Giphy/GiphyApiClient.cs",            // GIPHY pictures
        "src/Maswadda.Infrastructure/LoadTests/HttpLoadSender.cs",        // the requests of a Load Test card
        "src/Maswadda.Infrastructure/Repositories/RepositoryApi.cs",      // GitHub and Azure DevOps, for Repository cards
        "src/Maswadda.Infrastructure/Web/HttpApiRequestPort.cs",          // the request a user sends from an API Request card
        "src/Maswadda.Infrastructure/Web/HttpLinkPreviewService.cs"       // link previews
    ];

    /// <summary>What each catalogued feature is run by.</summary>
    private static readonly Dictionary<AiFeatureId, Type> FeaturePorts = new()
    {
        [AiFeatureId.FillCard] = typeof(Maswadda.Application.FillCard.IFillCardPort),
        [AiFeatureId.Summarize] = typeof(IAiTextAssistant),
        [AiFeatureId.Rewrite] = typeof(IAiTextAssistant),
        [AiFeatureId.AskMaswadda] = typeof(IAiTextAssistant),
        [AiFeatureId.SuggestBullets] = typeof(IBulletSuggestionPort),
        [AiFeatureId.Translate] = typeof(ICardLanguagePort),
        [AiFeatureId.AutoTitle] = typeof(ICardLanguagePort),
        [AiFeatureId.CodeCompletion] = typeof(IFillInTheMiddlePort),
        [AiFeatureId.AutoTag] = typeof(ICardClassifierPort),
        [AiFeatureId.MindMap] = typeof(ISpatialConversationPort),
        [AiFeatureId.BranchReply] = typeof(ISpatialConversationPort),
        [AiFeatureId.ScratchpadToCode] = typeof(IScratchpadToCodePipeline),
        [AiFeatureId.WebSummary] = typeof(IMcpToolHubPort),
        [AiFeatureId.Transcribe] = typeof(IAudioTranscriptionPort),
        [AiFeatureId.LiveDictation] = typeof(ILiveTranscriptionPort),
        [AiFeatureId.TimestampedTranscript] = typeof(ISpatialAudioWorkflowPort),
        [AiFeatureId.TextToSpeech] = typeof(ISpatialAudioWorkflowPort),
        [AiFeatureId.WordAlignment] = typeof(ISpatialAudioWorkflowPort),
        [AiFeatureId.ImageOcr] = typeof(IVisionOcrPort),
        [AiFeatureId.HybridSearch] = typeof(IHybridSearchPort),
        [AiFeatureId.RelatedCards] = typeof(IRelatedCardsPort),
        [AiFeatureId.CleanAudio] = typeof(IAudioProcessingPort),
        [AiFeatureId.BatchEnrichment] = typeof(IBatchEnrichmentQueuePort),
        [AiFeatureId.CodeChecker] = typeof(ICodeCheckModelPort),
        [AiFeatureId.CorrectWriting] = typeof(IWritingHelpPort),
        [AiFeatureId.ExplainSimply] = typeof(IWritingHelpPort),
        [AiFeatureId.WeekSummary] = typeof(IWeekSummaryPort),
        [AiFeatureId.AskPads] = typeof(IAskPadsPort),
        [AiFeatureId.PadChat] = typeof(IPadChatPort),
        [AiFeatureId.ChatCard] = typeof(IChatCardPort),
        [AiFeatureId.PadAgent] = typeof(IPadAgentPort),
        [AiFeatureId.PdfText] = typeof(IPdfTextPort),
        [AiFeatureId.AskPdf] = typeof(ILongTextAnswerPort),
        [AiFeatureId.AskPage] = typeof(ILongTextAnswerPort),
        [AiFeatureId.AskFolder] = typeof(ILongTextAnswerPort),
        [AiFeatureId.TaskSteps] = typeof(ITaskStepsPort),
        [AiFeatureId.ActionItems] = typeof(IActionItemsPort),
        [AiFeatureId.SuggestCards] = typeof(ICardSuggestionsPort),
        [AiFeatureId.MeetingPage] = typeof(IMeetingPagePort),
        [AiFeatureId.Slides] = typeof(Maswadda.Application.Slides.ISlidesPort),
        [AiFeatureId.TranslateCode] = typeof(ICodeHelpPort),
        [AiFeatureId.DiagramFromCode] = typeof(ICodeHelpPort),
        [AiFeatureId.ImproveCode] = typeof(ICodeHelpPort),
        [AiFeatureId.WriteDocs] = typeof(ICodeHelpPort),
        [AiFeatureId.WhatChanged] = typeof(ICodeHelpPort),
        [AiFeatureId.AgenticCode] = typeof(Maswadda.Application.AgenticCode.ICodeModelWorkers),
        [AiFeatureId.AskDatabase] = typeof(Maswadda.Application.Databases.IAskDatabasePort)
    };

    /// <summary>Features that still do something without their model, and why that is no stand-in for it.</summary>
    private static readonly AiFeatureId[] WorkWithoutTheirModel =
    [
        AiFeatureId.WebSummary,   // shows the search results themselves
        AiFeatureId.HybridSearch, // Idrak's own word search (Bm25)
        AiFeatureId.CleanAudio    // Idrak's own spectral denoiser
    ];

    /// <summary>
    /// Maswadda's own work where the rule wants Idrak: known cases that wait for the owner. This list may only get shorter.
    /// </summary>
    private static readonly string[] WaitingForTheOwner = [];

    [Fact]
    public void OnlyIdrak_IsReferencedForAi_AndOnlyByItsAdapter()
    {
        var problems = new List<string>();
        foreach (string project in Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            string name = Path.GetFileNameWithoutExtension(project);
            foreach (XElement reference in XDocument.Load(project).Descendants())
            {
                string include = (string?)reference.Attribute("Include") ?? string.Empty;
                bool package = reference.Name.LocalName == "PackageReference";
                bool idrak = include == "Idrak" || include.StartsWith("Idrak.", StringComparison.Ordinal);
                if (reference.Name.LocalName == "Reference")
                {
                    problems.Add($"{name} references the file {include}; use a package");
                }
                else if (package && idrak && name != Adapter)
                {
                    problems.Add($"{name} references {include}; only {Adapter} may");
                }
                else if (package && !idrak && !PlainPackages.Contains(include))
                {
                    problems.Add($"{name} references {include}, which is not known to be free of AI");
                }
            }
        }

        foreach (Type type in new[] { typeof(Maswadda.Domain.Entities.CanvasItem), typeof(AiFeatureCatalog), typeof(MaswaddaStorageOptions) })
        {
            problems.AddRange(type.Assembly.GetReferencedAssemblies()
                .Where(a => a.Name is "Idrak" || a.Name!.StartsWith("Idrak.", StringComparison.Ordinal))
                .Select(a => $"{type.Assembly.GetName().Name} uses {a.Name}"));
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void NoOtherAiLibraryOrService_IsNamedInTheCode()
    {
        IEnumerable<string> found = Sources().SelectMany(s => s.Lines
            .Where(l => OtherAi().IsMatch(l) || OnlineAi().IsMatch(l))
            .Select(l => $"{s.File}: {l.Trim()}"));
        Assert.Empty(found);

        IEnumerable<string> native = Sources().SelectMany(s => s.Lines
            .Select(l => NativeCall().Match(l))
            .Where(m => m.Success && !NativeLibraries.Contains(m.Groups[1].Value.ToLowerInvariant()))
            .Select(m => $"{s.File}: {m.Value}"));
        Assert.Empty(native);
    }

    [Fact]
    public void Models_AreDownloadedByIdrakOnly_AndNoneIsInTheCode()
    {
        Assert.Equal(
            WebFiles.Order(StringComparer.Ordinal),
            Sources().Where(s => s.Lines.Any(l => WebClient().IsMatch(l))).Select(s => s.File).Order(StringComparer.Ordinal));
        Assert.Empty(Sources().SelectMany(s => s.Lines.Where(l => ModelAddress().IsMatch(l)).Select(l => $"{s.File}: {l.Trim()}")));
        Assert.DoesNotContain(Files("*"), f => ModelFile().IsMatch(f));
    }

    [Fact]
    public async Task EveryCatalogedFeature_IsRunByAnIdrakAdapter()
    {
        Assert.Equal(AiFeatureCatalog.All.Select(f => f.Id).Order(), FeaturePorts.Keys.Order());
        Assert.Equal(AiFeatureCatalog.All.Where(f => f.FallbackDescription is not null).Select(f => f.Id).Order(), WorkWithoutTheirModel.Order());

        string data = Path.Combine(Path.GetTempPath(), $"MaswaddaIdrakOnly_{Guid.NewGuid():N}");
        try
        {
            var services = new ServiceCollection();
            services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = data });
            services.TryAddSingleton<IOperationTracker, OperationTracker>();
            services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
            await using ServiceProvider provider = services.BuildServiceProvider();
            foreach ((AiFeatureId feature, Type port) in FeaturePorts.Append(new(AiFeatureId.HybridSearch, typeof(ITextEmbeddingPort))))
            {
                Type adapter = provider.GetRequiredService(port).GetType();
                Assert.True(adapter.Assembly.GetName().Name == Adapter, $"{feature} is run by {adapter.FullName}, which is not in {Adapter}");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(data))
            {
                Directory.Delete(data, recursive: true);
            }
        }
    }

    [Fact]
    public void MaswaddasOwnStandIns_AreOnlyTheKnownOnes()
    {
        HashSet<string> found = Sources().SelectMany(s => s.Lines
            .Select(l => StandIn().Match(l))
            .Where(m => m.Success)
            .Select(m => $"{s.File["src/".Length..]} {m.Groups[1].Value}")).ToHashSet();
        Assert.Empty(found.Except(WaitingForTheOwner)); // new: call Idrak, or ask the owner
        Assert.Empty(WaitingForTheOwner.Except(found)); // gone: take it out of the list
    }

    private static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Maswadda.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("Maswadda.slnx was not found above the tests.");
    }

    /// <summary>Files under src, without build output, as paths from the root with forward slashes.</summary>
    private static IEnumerable<string> Files(string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root, "src"), pattern, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal));

    private static IEnumerable<(string File, IReadOnlyList<string> Lines)> Sources() =>
        Files("*.cs").Select(f => (f, (IReadOnlyList<string>)[.. File.ReadLines(Path.Combine(Root, f)).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))]));

    [GeneratedRegex(@"^\s*(global\s+)?using\s+(static\s+)?(\w+\s*=\s*)?(Microsoft\.ML|TorchSharp|TensorFlow|LLama|OpenAI|Anthropic|OllamaSharp|Microsoft\.SemanticKernel|Microsoft\.Extensions\.AI|Whisper|Tesseract|OpenCvSharp|Emgu|Azure\.AI|Google\.Cloud|Microsoft\.CognitiveServices|System\.Speech|Windows\.Media\.(Ocr|Speech))\b")]
    private static partial Regex OtherAi();

    [GeneratedRegex(@"api\.openai\.com|api\.anthropic\.com|generativelanguage\.googleapis|openai\.azure\.com|(api-inference|router)\.huggingface|openrouter\.ai|localhost:11434", RegexOptions.IgnoreCase)]
    private static partial Regex OnlineAi();

    [GeneratedRegex("(?:DllImport|LibraryImport)\\(\\s*\"([^\"]+)\"")]
    private static partial Regex NativeCall();

    [GeneratedRegex(@"\b(new\s+(HttpClient|WebClient|HttpRequestMessage)\b|(readonly|static)\s+HttpClient\b|WebRequest\.Create|HttpClient\s+_?\w+\s*[,;)=])")]
    private static partial Regex WebClient();

    [GeneratedRegex(@"huggingface\.co/\S*resolve/|https?://\S+\.(safetensors|gguf|onnx|ggml|tflite|pt)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ModelAddress();

    [GeneratedRegex(@"\.(safetensors|gguf|onnx|ggml|tflite|pt|pth|rnnn|mlmodel)$", RegexOptions.IgnoreCase)]
    private static partial Regex ModelFile();

    /// <summary>Methods whose names say they do a model's or a comparer's work.</summary>
    [GeneratedRegex(@"^(?!.*\brecord\b).*\b(?:static|private|public|internal|protected)\b[^=;(""]*(?:\([^)=;]*\)\s*)?\b(\w*(?:Cosine\w*|DotProduct\w*|Euclidean\w*|Centroid|Silhouette|Heuristic\w*|KeywordVector|HashedVector|Classify\w*Glyph|Cluster|DistributeWords\w*))\s*\(")]
    private static partial Regex StandIn();
}
