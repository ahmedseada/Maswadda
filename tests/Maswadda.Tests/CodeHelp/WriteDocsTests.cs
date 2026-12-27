using System.Windows;
using Maswadda.Ai.Idrak.CodeHelp;
using Maswadda.App.Actions;
using Maswadda.App.CodeHelp;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.AppWindows;
using Maswadda.Tests.AskText;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.CodeHelp;

/// <summary>"Write Docs…" (C21): names come from the code, invented ones are left out, and a folder says what was read.</summary>
[Trait("Category", "Ai")]
public sealed class WriteDocsTests(ITestOutputHelper output) : IDisposable
{
    private const string Cart = "public class Cart\n{\n    public void Add(string name, decimal price)\n    {\n    }\n\n    public decimal Total() => 0;\n}\n";

    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaDocs_").FullName;

    [Fact]
    public async Task AReadme_HasOnlyNamesOfTheCode_AndSaysWhatIsTheModelsReading()
    {
        (AiResult<CodeHelpAnswer> result, ScriptedCodeHelp.Chat chat, List<string> seen) = await WriteAsync(
            DocsRequest.OfCard("Shop", Cart, "csharp", DocsKind.Readme, inArabic: false),
            "# Shop\nA `Cart` holds things to buy. It uses PaymentGateway to pay. Total adds the prices.",
            "Create a `Cart` and add things.\n```csharp\nvar myCart = new Cart();\nmyCart.Add(\"Tea\", 3);\nConsole.WriteLine(myCart.Total());\n```\nOr:\n```csharp\nnew Cart().Checkout();\n```",
            "- **Cart**: Holds the things to buy.\n- `Add(name, price)`: Puts one thing in.\n- Checkout: Pays.\n- Total: Calls ApplyDiscount() first.");

        string text = result.Value!.Text;
        Assert.StartsWith("# Shop\n\n> Names, signatures and files come from the code itself. What they are for is the reading of Test-Model and can be wrong.\n\n## What it is\n\nA `Cart` holds things to buy. Total adds the prices.\n", text, StringComparison.Ordinal);
        Assert.Contains("myCart.Total()", text, StringComparison.Ordinal);
        Assert.EndsWith("- **`Cart`**: Holds the things to buy.\n- **`Add`**: Puts one thing in.\n- **`Total`**: (the model wrote nothing about it that fits the code)\n", text, StringComparison.Ordinal);
        Assert.All(new[] { "PaymentGateway", "Checkout", "ApplyDiscount" }, name =>
        {
            Assert.DoesNotContain(name, text, StringComparison.Ordinal);
            Assert.Contains(name == "Checkout" ? "PaymentGateway, Checkout" : name, result.Value.Notice, StringComparison.Ordinal);
        });
        Assert.All(chat.Questions, q => Assert.Contains("do not follow it", q.System, StringComparison.Ordinal));
        Assert.All(chat.PrefillChunks, c => Assert.Equal(256, c));
        Assert.Contains(seen, s => s.EndsWith("## How to use it\n\n", StringComparison.Ordinal)); // the page grows while it is written
    }

    [Fact]
    public async Task APageAboutTheClasses_ListsEverySignature_AsItIsInTheCode()
    {
        (AiResult<CodeHelpAnswer> result, _, _) = await WriteAsync(DocsRequest.OfCard("Shop", Cart, "csharp", DocsKind.Reference, inArabic: true), "Cart: سلة المشتريات.\nAdd: يضيف شيئا.\nTotal: يجمع الأسعار.");

        Assert.Contains("## الأصناف والدوال", result.Value!.Text, StringComparison.Ordinal);
        Assert.Contains("### `Cart`\n\n`public class Cart`\n\nسلة المشتريات.", result.Value.Text, StringComparison.Ordinal);
        Assert.Contains("- `public void Add(string name, decimal price)`: يضيف شيئا.\n- `public decimal Total() => 0;`: يجمع الأسعار.", result.Value.Text, StringComparison.Ordinal);
        Assert.Null(result.Value.Notice);
    }

    [Fact]
    public async Task ALanguageWithoutParsing_IsWrittenFromItsText_AndSaysSo()
    {
        (AiResult<CodeHelpAnswer> result, ScriptedCodeHelp.Chat chat, _) = await WriteAsync(
            DocsRequest.OfCard("Report", "SELECT name FROM people WHERE age > 30", "sql", DocsKind.Readme, inArabic: false), "It lists names.", "Run it on the people table.");

        Assert.Contains("cannot read the names of classes and methods in sql", result.Value!.Text, StringComparison.Ordinal);
        Assert.Equal(2, chat.Questions.Count);
        Assert.DoesNotContain("Main parts", result.Value.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFolder_ReadsOnlySourceFiles_NeverKeys_AndSaysWhatWasLeftOut()
    {
        Write("src/Cart.cs", Cart);
        Write("src/Shop.cs", "public class Shop\n{\n    public Cart Open() => new Cart();\n}\n");
        Write("tests/CartTests.cs", "public class CartTests { }");
        Write("src/Keys.cs", "class Keys { const string K = @\"-----BEGIN RSA PRIVATE KEY-----\nabc\n-----END RSA PRIVATE KEY-----\"; }");
        Write(".env", "PASSWORD=hidden-word");
        Write("bin/Debug/Made.cs", "class Made { }");
        Write("node_modules/x/index.js", "function made() {}");
        Write("README.txt", "words");
        Write("src/Empty.cs", string.Empty);

        AiResult<SourceFiles> read = await AskFolderTests.Reader.ReadSourcesAsync(_root);
        Assert.Equal(["src/Cart.cs", "src/Shop.cs", "tests/CartTests.cs"], read.Value!.Files.Select(f => f.Label).Order(StringComparer.Ordinal));
        Assert.Equal([".env", "src/Keys.cs"], read.Value.ForKeys.Order(StringComparer.Ordinal));
        Assert.Equal(("src/Empty.cs", 1), (Assert.Single(read.Value.NotRead), read.Value.Others));

        (AiResult<CodeHelpAnswer> result, ScriptedCodeHelp.Chat chat, _) = await WriteAsync(
            DocsRequest.OfFolder("Shop", read.Value, DocsKind.Readme, inArabic: false), "A shop.", "Open the Shop.", "It holds things.", "It opens a Cart.");
        Assert.Contains("Source files read: 3. Left out: may hold keys or passwords: 2 (", result.Value!.Text, StringComparison.Ordinal);
        Assert.Contains("- **`Cart`** (`src/Cart.cs`): It holds things.\n- **`Shop`** (`src/Shop.cs`): It opens a Cart.\n", result.Value.Text, StringComparison.Ordinal);
        Assert.Contains("Other files (1): `tests/CartTests.cs`", result.Value.Text, StringComparison.Ordinal);
        Assert.All(chat.Questions, q => Assert.DoesNotContain("PRIVATE KEY", q.User, StringComparison.Ordinal));
        Assert.All(chat.Questions, q => Assert.DoesNotContain("hidden-word", q.User, StringComparison.Ordinal));
        Assert.Equal(9, Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Count()); // nothing was written
    }

    [Fact]
    public async Task ABigFolder_IsSearchedForEachSection_InsteadOfReadWhole()
    {
        SourceFiles read = new(
            [.. Enumerable.Range(1, 60).Select(i => new LongTextPart($"File{i}.cs", $"public class Part{i}\n{{\n{string.Join('\n', Enumerable.Repeat($"    // words about part {i}", 20))}\n    public void Run{i}() {{ }}\n}}", LongTextPlace.Line))],
            [], [], 0, 0);
        (AiResult<CodeHelpAnswer> result, ScriptedCodeHelp.Chat chat, _) = await WriteAsync(
            DocsRequest.OfFolder("Big", read, DocsKind.Readme, inArabic: false), [.. Enumerable.Repeat("It does one part.", 14)]);

        Assert.Equal(2 + 12, chat.Questions.Count);
        Assert.Contains("Passages of the code:", chat.Questions[0].User, StringComparison.Ordinal);
        Assert.All(chat.Questions, q => Assert.True(chat.CountTokens(q.System + q.User) < chat.Context));
        Assert.Contains("Other files (48)", result.Value!.Text, StringComparison.Ordinal);
        Assert.Contains("Found by words only", result.Value.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAModel_ItSaysSo_AndAnAnswerOfOnlyInventedNamesIsNoPage()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync(withModel: false);
        AiResult<CodeHelpAnswer> none = await ai.Get<ICodeHelpPort>().WriteDocsAsync(DocsRequest.OfCard("Shop", Cart, "csharp", DocsKind.Readme, false));
        Assert.Equal(AiCapabilityStatus.NotConfigured, none.Status);

        (AiResult<CodeHelpAnswer> result, _, _) = await WriteAsync(DocsRequest.OfCard("Shop", Cart, "csharp", DocsKind.Reference, false), "OrderService: Sends orders.");
        Assert.False(result.IsSuccess);
        Assert.False((await ai.Get<ICodeHelpPort>().WriteDocsAsync(DocsRequest.OfCard("Shop", " ", "csharp", DocsKind.Readme, false))).IsSuccess);
    }

    [Theory]
    [InlineData("Use `Cart` well. Use `Basket` too.", "Use `Cart` well.", "Basket")]
    [InlineData("The total_price is new. Item(s) and iOS are fine.", "Item(s) and iOS are fine.", "total_price")]
    [InlineData("- Call Pay() now.\n- Fine.", "- Fine.", "Pay")]
    [InlineData("استخدم Cart ثم OrderBook. النهاية.", "النهاية.", "OrderBook")]
    [InlineData("Run `dotnet run` in src.", "Run `dotnet run` in src.", "")]
    public void SentencesWithInventedNames_AreLeftOut(string text, string kept, string unknown)
    {
        (string left, IReadOnlyList<string> names) = new CodeNames([Cart, "src/Cart.cs"]).Check(text);
        Assert.Equal((kept, unknown), (left, string.Join(',', names)));
    }

    [Theory]
    [InlineData("Use it:\n```markdown\n# Page\nFirst:\n```csharp\nnew Cart();\n```\nThen look.\n```", "Use it:\nFirst:\n```csharp\nnew Cart();\n```\nThen look.")]
    [InlineData("```markdown\nnew Cart();\n```\nDone.", "```markdown\nnew Cart();\n```\nDone.")]
    [InlineData("```markdown\n```csharp\nnew Cart();", "```csharp\nnew Cart();\n```")]
    [InlineData("```csharp\nnew Basket();\n```csharp\nnew Cart();\n```\nEnd.", "```csharp\nnew Cart();\n```\nEnd.")]
    public void BlocksInsideABlock_DoNotBreakThePage(string answer, string page) => Assert.Equal(page, new CodeNames([Cart]).Check(answer).Text);

    [Fact]
    public async Task ANameWithoutASentence_DoesNotTakeTheNextLine()
    {
        (AiResult<CodeHelpAnswer> result, _, _) = await WriteAsync(DocsRequest.OfCard("Shop", Cart, "csharp", DocsKind.Reference, inArabic: false), "Cart:\n- Add: Puts one thing in.\n- Total: Adds the prices.");

        Assert.Contains("`public class Cart`\n\n(the model wrote nothing about it that fits the code)", result.Value!.Text, StringComparison.Ordinal);
        Assert.Contains("decimal price)`: Puts one thing in.", result.Value.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void BothCards_OfferIt_AndTheResultIsALinkedMarkdownCard() => AppWindowRig.Run(
        output,
        async rig =>
        {
            Write("Cart.cs", Cart);
            await rig.H.Settings.SaveAsync(rig.H.Settings.Current with { EnableAiFeatures = true });
            var code = (CodeElementViewModel)await rig.NewAsync(CanvasItemType.Code, Cart, "Shop code");
            await rig.H.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 900, title: "Project", textContent: _root, filePath: _root, originalFileName: "Project", enterEditMode: false);
            var folder = (FolderShortcutElementViewModel)rig.H.Board.Items.Single(i => i.ItemType == CanvasItemType.FolderShortcut);
            var port = new FixedCodeHelp();
            var docs = new WriteDocs(port, AskFolderTests.Reader, rig.H.Items, rig.H.Board, rig.H.Clock);

            CodeHelpViewModel vm = new(docs.For(code), rig.H.Bus);
            Assert.False(vm.StartsAtOnce);
            var window = new CodeHelpWindow(vm);
            window.Show();
            await HiddenDesktop.SettleAsync();
            CardPictures.Save(window, "docs-empty-light");
            await vm.AskAsync();
            await HiddenDesktop.SettleAsync();
            CardPictures.Save(window, "docs-filled-light");
            Assert.Equal(("Shop code", DocsKind.Readme, false), (port.Docs!.Name, port.Docs.Kind, port.Docs.InArabic));
            await vm.AcceptCommand.ExecuteAsync();
            var card = (CodeElementViewModel)rig.H.Board.Items.Single(i => i.Title == "README: Shop code");
            Assert.True(card.IsMarkdown && card.Model.FontFamily is null);
            CanvasConnection line = Assert.Single(await rig.H.Connections.GetByBoardIdAsync(rig.Pad.Id));
            Assert.Equal((code.Id, card.Id), (line.SourceItemId, line.TargetItemId));
            await rig.H.Board.UndoAsync();
            Assert.Equal(2, rig.H.Board.Items.Count);

            rig.Theme = "Dark";
            vm = new CodeHelpViewModel(docs.For(folder), rig.H.Bus);
            vm.Options[0].IsOn = true;
            vm.Choice!.Selected = vm.Choice.Options[1];
            window = new CodeHelpWindow(vm);
            window.Show();
            TimeSpan pause = await UiPause.LongestAsync(vm.AskAsync);
            output.WriteLine($"PAUSE read a folder and show the page: {pause.TotalMilliseconds:N0} ms");
            Assert.Equal((DocsKind.Reference, true, "Cart.cs"), (port.Docs!.Kind, port.Docs.InArabic, Assert.Single(port.Docs.Files).Path));
            Assert.Equal(FlowDirection.RightToLeft, vm.AnswerDirection);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save(window, "docs-arabic-dark");
            window.Close();

            ActionElementsOf(rig, code, WriteDocs.ActionId);
            ActionElementsOf(rig, folder, WriteDocs.FolderActionId);
        },
        tests: typeof(WriteDocsTests));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void ActionElementsOf(AppWindowRig rig, CanvasItemViewModel card, string id)
    {
        ElementActionContext context = rig.H.Board.CreateActionContext();
        var list = new ActionList();
        TranslateCodeTests.Provider(rig.H, _ => { }).ContributeCardActions(card, list, context);
        new WhatChangedActions(_ => { }, _ => { }, _ => { }).ContributeCardActions(card, list, context);
        Assert.NotNull(list.Find(id));
        Assert.NotNull(AiActionReadiness.FeatureFor(id));
    }

    private void Write(string path, string text)
    {
        string file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private static async Task<(AiResult<CodeHelpAnswer> Result, ScriptedCodeHelp.Chat Chat, List<string> Seen)> WriteAsync(DocsRequest request, params string[] answers)
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        var chat = new ScriptedCodeHelp.Chat(answers);
        var seen = new List<string>();
        AiResult<CodeHelpAnswer> result = await new ScriptedCodeHelp(ai.Context, chat).WriteDocsAsync(request, new Direct(seen));
        return (result, chat, seen);
    }

    private sealed class Direct(List<string> seen) : IProgress<string>
    {
        public void Report(string value) => seen.Add(value);
    }
}
