using Maswadda.Application.Ports;

namespace Maswadda.Tests.CodeHelp;

/// <summary>A model that always answers the same, for the cards and the window.</summary>
internal sealed class FixedCodeHelp : ICodeHelpPort
{
    public Task<AiResult<CodeHelpAnswer>> TranslateAsync(string code, string from, string to, IProgress<string>? preview = null, CancellationToken ct = default) =>
        Answer($"{from} > {to}");

    public Task<AiResult<CodeHelpAnswer>> DrawDiagramAsync(string code, string language, IProgress<string>? preview = null, CancellationToken ct = default) =>
        Answer("flowchart TD\n  A --> B");

    private static Task<AiResult<CodeHelpAnswer>> Answer(string text) => Task.FromResult(AiResult<CodeHelpAnswer>.Ok(new CodeHelpAnswer(text, "Test-Model")));
}
