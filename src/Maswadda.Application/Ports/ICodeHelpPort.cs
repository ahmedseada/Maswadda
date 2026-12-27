using Maswadda.Application.CodeHelp;

namespace Maswadda.Application.Ports;

/// <summary>
/// Help with code on the model chosen for it (Settings → AI &amp; Models → Code help): any installed chat or coder model. The
/// answers are not run or tested. Code that is too long to come back whole fails instead of losing its end.
/// </summary>
public interface ICodeHelpPort
{
    /// <summary>The code written again in <paramref name="to"/> (C10). The languages are names for a reader ("C#").</summary>
    Task<AiResult<CodeHelpAnswer>> TranslateAsync(string code, string from, string to, IProgress<string>? preview = null, CancellationToken ct = default);

    /// <summary>A Mermaid diagram of the code (C11). It is the model's text: whether Mermaid can draw it is not checked here.</summary>
    Task<AiResult<CodeHelpAnswer>> DrawDiagramAsync(string code, string language, IProgress<string>? preview = null, CancellationToken ct = default);

    /// <summary>A cleaner version of the code that should do the same (C14), with doc comments when <paramref name="docComments"/>.</summary>
    Task<AiResult<CodeHelpAnswer>> ImproveAsync(string code, string language, bool docComments, IProgress<string>? preview = null, CancellationToken ct = default);

    /// <summary>What changed in each file, in plain English, and a commit message for all of it (C9). Long changes are read in parts.</summary>
    Task<AiResult<ChangeSummary>> SummarizeChangesAsync(FolderChanges changes, IProgress<string>? preview = null, CancellationToken ct = default);

    /// <summary>
    /// A README, or a page about the classes and methods, as Markdown (C21). Names, signatures and files come from the code; a
    /// sentence of the model that names something which is not in the code is left out. A big project is read in parts.
    /// </summary>
    Task<AiResult<CodeHelpAnswer>> WriteDocsAsync(DocsRequest request, IProgress<string>? preview = null, CancellationToken ct = default);
}

/// <summary>What the model wrote.</summary>
/// <param name="Model">The model that wrote it.</param>
/// <param name="Notice">Something the user should know about it (the model has no chat template), or null.</param>
/// <param name="Problem">Why it cannot be used as it is, or null. It is shown all the same.</param>
public sealed record CodeHelpAnswer(string Text, string Model, string? Notice = null, string? Problem = null);
