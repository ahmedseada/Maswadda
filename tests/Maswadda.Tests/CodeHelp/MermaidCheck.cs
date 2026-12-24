using System.Text;

namespace Maswadda.Tests.CodeHelp;

/// <summary>Asks the app's bundled Mermaid, in Node, whether it can read a diagram.</summary>
internal static class MermaidCheck
{
    // Mermaid's parser wants a page; it only looks at it.
    private const string Script = """
        const fs = require('fs'), vm = require('vm');
        globalThis.window = globalThis; globalThis.self = globalThis;
        const el = () => ({ style: {}, setAttribute() {}, appendChild() {}, querySelector() { return null; }, querySelectorAll() { return []; }, innerHTML: '', childNodes: [], content: {}, attributes: [] });
        globalThis.document = { createElement: el, createElementNS: el, querySelector: () => null, querySelectorAll: () => [], addEventListener() {}, body: el(), documentElement: el(),
          implementation: { createHTMLDocument: () => globalThis.document }, createDocumentFragment: el, createNodeIterator: () => ({ nextNode: () => null }), importNode: x => x, getElementsByTagName: () => [] };
        globalThis.addEventListener = () => {};
        vm.runInThisContext(fs.readFileSync(MERMAID, 'utf8'));
        globalThis.mermaid.parse(Buffer.from(SOURCE, 'base64').toString('utf8')).then(r => console.log('OK ' + r.diagramType), e => { console.error(e.message || String(e)); process.exit(1); });
        """;

    public static Task<(bool Ran, string Output)> ParseAsync(string source)
    {
        string mermaid = Path.Combine(AppContext.BaseDirectory, "Assets", "Mermaid", "mermaid.min.js").Replace('\\', '/');
        return ProgramRun.RunAsync("JavaScript", Script
            .Replace("MERMAID", $"'{mermaid}'", StringComparison.Ordinal)
            .Replace("SOURCE", $"'{Convert.ToBase64String(Encoding.UTF8.GetBytes(source))}'", StringComparison.Ordinal));
    }
}
