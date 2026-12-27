using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.TestWriting;
using Xunit;

namespace Maswadda.Tests.TestWriting;

public sealed class CodeSearchIndexTests
{
    [Fact]
    public async Task CodeIndex_FindsTheDeclaringFile_ByTheWordsOfItsIdentifiers_AndLeavesOutTheRest()
    {
        string root = Directory.CreateTempSubdirectory("maswadda-codeindex").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "Checkout.cs"), "public class InvoiceTotalCalculator\n{\n    public decimal AddShippingFee(decimal total) => total;\n}");
            File.WriteAllText(Path.Combine(root, "Weather.cs"), "public class ForecastReader { public string ReadToday() => string.Empty; }");
            SymbolFileIndex index = SymbolFileIndex.Build(root, new IdrakKeywordSearch());

            CodeSearchHit hit = Assert.Single(await index.SearchAsync("the shipping fee is added to the invoice", 5));

            Assert.Equal("Checkout.cs", hit.RelativePath);
            Assert.Contains("AddShippingFee", hit.MatchedSymbols);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Symbols_AreDeclarations_NotCalls_AlsoTheMethodsOfAScriptClass()
    {
        Assert.Equal(
            ["Shop", "Shop", "Total", "PayAsync"],
            Names("a.cs", "public class Shop\n{\n    public Shop(int size)\n    {\n    }\n    public int Total(int x)\n    {\n        return Sum(x);\n    }\n    async Task PayAsync()\n    {\n        await Send(1);\n        throw Fail(2);\n        new Shop(3);\n    }\n}"));
        Assert.Equal(["Point", "Line", "Old"], Names("b.cs", "public readonly record struct Point(int X);\nrecord class Line(Point A);\npublic record Old();"));
        Assert.Equal(
            ["Kind", "Base", "Cart", "constructor", "add", "total", "round", "load"],
            Names("a.ts", "export enum Kind { A }\nexport abstract class Base {}\nclass Cart {\n  constructor(private items: Item[] = []) {\n  }\n  public add(item: Item): void {\n    if (item) {\n    }\n    this.save(item);\n    each(item, () => {\n    });\n  }\n  get total(): number {\n  }\n}\nfunction round(x: number) {\n}\nexport const load = async (url) => fetch(url);"));

        static IEnumerable<string> Names(string path, string text) => SymbolFileIndex.ExtractSymbols(path, text).Select(s => s.Name);
    }
}
