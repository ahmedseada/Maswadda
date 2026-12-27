using Maswadda.Application.CodeHelp;
using Maswadda.Application.Ports;

namespace Maswadda.Tests.CodeHelp;

/// <summary>A model that always answers the same, for the cards and the window.</summary>
internal sealed class FixedCodeHelp : ICodeHelpPort
{
    public Task<AiResult<CodeHelpAnswer>> TranslateAsync(string code, string from, string to, IProgress<string>? preview = null, CancellationToken ct = default) =>
        Answer($"{from} > {to}");

    public Task<AiResult<CodeHelpAnswer>> DrawDiagramAsync(string code, string language, IProgress<string>? preview = null, CancellationToken ct = default) =>
        Answer("flowchart TD\n  A --> B");

    public Task<AiResult<CodeHelpAnswer>> ImproveAsync(string code, string language, bool docComments, IProgress<string>? preview = null, CancellationToken ct = default) =>
        Answer(docComments ? "/// <summary>Adds.</summary>\nint Add(int a, int b) => a + b;" : "int Add(int a, int b) => a + b;");

    public Task<AiResult<ChangeSummary>> SummarizeChangesAsync(FolderChanges changes, IProgress<string>? preview = null, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ChangeSummary>.Ok(new ChangeSummary([.. changes.Files.Select(f => (f, "It is different."))], "Change things", changes.NotRead, "Test-Model")));

    public DocsRequest? Docs { get; private set; }

    public Task<AiResult<CodeHelpAnswer>> WriteDocsAsync(DocsRequest request, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        Docs = request;
        return Answer(request.InArabic ? $"# {request.Name}\n\n## ما هو\n\nبرنامج صغير يجمع الأسعار في سلة واحدة." : $"# {request.Name}\n\n## What it is\n\nA small program.");
    }

    private static Task<AiResult<CodeHelpAnswer>> Answer(string text) => Task.FromResult(AiResult<CodeHelpAnswer>.Ok(new CodeHelpAnswer(text, "Test-Model")));
}
