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
}
