using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.Ai;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.FillCard;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Tests.CodeHelp;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.FillCard;

/// <summary>
/// Opt-in (MASWADDA_REAL_MODELS_DIR): 24 requests to ✦ by a real model, 6 of them in Arabic (W18). The requests and their right
/// answers were written before the first run and are not changed after it.
/// </summary>
[Trait("Category", "RealModels")]
public sealed class RealModelFillCardTests(ITestOutputHelper output)
{
    private sealed record Sample(string Name, CanvasItemType Type, string Prompt, Func<string, bool> IsRight, string? Stored = null, string? Language = null);

    private static readonly Sample[] Samples =
    [
        new("diagram-login", CanvasItemType.Mermaid, "The login flow: the user enters a password. If it is right, open the home page. If it is wrong, show an error and ask again.",
            s => Has(Mermaid(s), "password", "home", "error")),
        new("diagram-order-ar", CanvasItemType.Mermaid, "مخطط لطلب في متجر: يدفع العميل، ثم نشحن الطلب، ثم يستلمه العميل", s => Has(Mermaid(s), "دفع", "شحن", "ستلم")),
        new("diagram-add", CanvasItemType.Mermaid, "add a step Test after Build", s => Has(Mermaid(s), "Plan", "Build", "Test"), "flowchart TD\n    A[\"Plan\"] --> B[\"Build\"]"),
        new("tasks-five", CanvasItemType.TaskList, "what I need for a picnic, exactly five things", s => Lines(s) is { Length: 5 } l && l.All(x => x.TrimStart().StartsWith("[ ]", StringComparison.Ordinal))),
        new("tasks-add", CanvasItemType.TaskList, "add two tasks: charge the camera, and print the map",
            s => Lines(s) is { Length: 5 } l && l[0] == "[x] Buy tickets" && l[1] == "[ ] Book the hotel" && l[2] == "[ ] Pack the bag" && Has(s, "camera", "map"),
            "[x] Buy tickets\n[ ] Book the hotel\n[ ] Pack the bag"),
        new("tasks-shop-ar", CanvasItemType.TaskList, "قائمة تسوق فيها خبز وحليب وبيض", s => Lines(s).Length == 3 && Has(s, "خبز", "حليب", "بيض")),
        new("bullets-three", CanvasItemType.BulletList, "three advantages of remote work", s => Lines(s).Length == 3),
        new("bullets-shorter", CanvasItemType.BulletList, "make it shorter, two points only", s => Lines(s).Length == 2,
            "The new office is closer to the station\nThe rent is lower than now\nThere are more meeting rooms\nParking is free for guests"),
        new("tree-folders", CanvasItemType.TreeView, "a folder tree: src with api and web in it, and tests with unit in it", s => Below(s, "src", "api") && Below(s, "src", "web") && Below(s, "tests", "unit")),
        new("tree-ar", CanvasItemType.TreeView, "شجرة المشروع: الواجهة وتحتها الصفحات والألوان، ثم الخادم وتحته قاعدة البيانات",
            s => Below(s, "الواجهة", "الصفحات") && Below(s, "الواجهة", "الألوان") && Below(s, "الخادم", "قاعدة البيانات")),
        new("code-python", CanvasItemType.Code, "a Python function is_even(n) that returns True for even numbers", s => Has(s, "def is_even(n", "% 2")),
        new("code-add", CanvasItemType.Code, "add a Multiply method like it", s => Has(s, "Add(int a, int b)", "a + b", "Multiply(int a, int b)", "a * b"), "int Add(int a, int b) => a + b;", "csharp"),
        new("table-planets", CanvasItemType.Table, "three planets with their number of moons: Earth 1, Mars 2, Neptune 16",
            s => Table(s).GetBodyRows() is { Count: 3 } r && Row(r, "Earth", "1") && Row(r, "Mars", "2") && Row(r, "Neptune", "16")),
        new("table-staff-ar", CanvasItemType.Table, "جدول بالموظفين وأقسامهم: أحمد في المبيعات، وسارة في التصميم",
            s => Table(s).GetBodyRows() is { Count: 2 } r && Row(r, "أحمد", "المبيعات") && Row(r, "سارة", "التصميم")),
        new("table-add", CanvasItemType.Table, "add tea for 3", s => Table(s).GetBodyRows() is { Count: 2 } r && Row(r, "Coffee", "5") && Row(r, "Tea", "3"),
            """{"hasHeaderRow":true,"cells":[["Item","Price"],["Coffee","5"]]}"""),
        new("api-post", CanvasItemType.ApiRequest, "POST https://api.example.com/users with a JSON body: name Sara, age 30",
            s => Api(s) is { Method: "POST", Address: "https://api.example.com/users", BodyKind: ApiBodyKind.Json } r && JsonNode.Parse(r.Body) is JsonObject b && b["name"]?.ToString() == "Sara" && b["age"]?.ToString() == "30"),
        new("api-add", CanvasItemType.ApiRequest, "add the header Accept: application/json, and page 2 in the query",
            s => Api(s) is { Method: "GET", Address: "https://api.example.com/users" } r && r.Headers.Any(h => Is(h, "Accept", "application/json")) && r.Query.Any(q => Is(q, "page", "2")),
            """{"method":"GET","address":"https://api.example.com/users"}"""),
        new("command-big-files", CanvasItemType.Command, "list the files in this folder that are bigger than 10 MB",
            s => CommandElementCore.Load(s).Command is var c && Regex.IsMatch(c, "Get-ChildItem|gci|\\bls\\b|\\bdir\\b", RegexOptions.IgnoreCase) && Regex.IsMatch(c, "10 ?MB|10 ?\\* ?1MB|10485760", RegexOptions.IgnoreCase)
                && c.Contains("-gt", StringComparison.OrdinalIgnoreCase) && !Has(c, "Remove-Item")),
        new("steps-tea", CanvasItemType.Steps, "how to make tea, four steps", s => StepsElementCore.Load(s).Rows.Count == 4),
        new("steps-publish-ar", CanvasItemType.Steps, "خطوات نشر التطبيق: نختبره، ثم نبنيه، ثم ننشره", s => StepsElementCore.Load(s).Rows is { Count: 3 } r && r[2].Text.Contains("نشر", StringComparison.Ordinal)),
        new("assumptions", CanvasItemType.Assumptions, "we assume that the users have internet, and that the server is paid until June",
            s => AssumptionsElementCore.Load(s).Rows is { Count: 2 } r && r.All(a => a.State == AssumptionState.Open) && Has(r[0].Text, "internet") && Has(r[1].Text, "June")),
        new("text-one-sentence", CanvasItemType.Text, "make it one sentence", s => Lines(s).Length == 1 && Regex.Count(s, @"[.!?](\s|$)") <= 1 && s.Length < 170 && Has(s, "Friday"),
            "We met on Friday to talk about the new shop. Everybody agreed that the name is good. The colours are still open, and Mona will bring three examples next week. Karim asked for a lower budget."),
        new("reminder-ar", CanvasItemType.Reminder, "ذكرني أتصل بمنى بكرة الساعة 9 الصبح",
            s => ReminderElementCore.Load(s, new FakeDateTimeProvider(DateTimeOffset.UtcNow)) is var r && r.DueLocal == DateTime.Today.AddDays(1).AddHours(9) && Has(r.Text, "منى")),
        new("contact", CanvasItemType.Contact, "Mona Ali, designer at Nile, mona@nile.example, 0100 555 0199",
            s => ContactElementCore.Load(s) is { Name: "Mona Ali", Company: "Nile", Email: "mona@nile.example" } c && Has(c.Role, "designer") && ContactElementCore.NormalizePhone(c.Phone) == "01005550199")
    ];

    [Theory]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen3-8B")]
    public async Task TheAnswers_FitTheirCards(string model)
    {
        Assert.Equal((24, 6), (Samples.Length, Samples.Count(s => Regex.IsMatch(s.Prompt, @"\p{IsArabic}"))));
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model);
        if (ai is null)
        {
            return;
        }

        var clock = new FakeDateTimeProvider(DateTimeOffset.UtcNow);
        (int fit, int right) = (0, 0);
        foreach (Sample sample in Samples)
        {
            CardFill fill = CardFills.Of(sample.Type, sample.Language)!;
            var watch = Stopwatch.StartNew();
            AiResult<FillCardReply> asked = await ai.Get<IFillCardPort>().WriteAsync(fill.Ask(sample.Prompt, sample.Type.ToString(), sample.Stored, sample.Stored is null, null));
            double seconds = watch.Elapsed.TotalSeconds;
            Assert.True(asked.IsSuccess, asked.Message);
            FillCardReply reply = asked.Value!;
            FillResult taken = reply.Problem is { } problem ? FillResult.DoesNotFit(problem) : fill.Take(sample.Stored, reply.Text, clock);
            if (taken.Stored is { } stored && sample.Type == CanvasItemType.Mermaid)
            {
                (bool drawn, string said) = await MermaidCheck.ParseAsync(Mermaid(stored));
                taken = drawn ? taken : FillResult.DoesNotFit(said);
            }

            bool isRight = taken.Stored is { } filled && sample.IsRight(filled);
            fit += taken.Stored is null ? 0 : 1;
            right += isRight ? 1 : 0;
            output.WriteLine($"## {reply.Model} | {sample.Name} | {seconds:0.0} s | {(isRight ? "RIGHT" : taken.Stored is null ? $"DOES NOT FIT: {taken.Problem}" : "FITS, WRONG")} {reply.Notice} {taken.Note}\n{reply.Text}\n");
        }

        output.WriteLine($"{model}: {fit} of {Samples.Length} fit, {right} right");
    }

    private static bool Has(string text, params string[] words) => words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static string Mermaid(string stored) => MermaidElementCore.Load(stored).Source;

    private static TableElementCore Table(string stored) => TableElementCore.Load(stored);

    private static bool Row(IReadOnlyList<IReadOnlyList<string>> rows, string first, string second) =>
        rows.Any(r => r.Count >= 2 && r[0].Contains(first, StringComparison.OrdinalIgnoreCase) && r[1].Contains(second, StringComparison.OrdinalIgnoreCase));

    private static ApiRequestData Api(string stored) => ApiRequestElementCore.Load(stored).Data;

    private static bool Is(ApiRow row, string name, string value) => row.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && row.Value == value;

    /// <summary>The child stands below the parent, one level deeper.</summary>
    private static bool Below(string tree, string parent, string child)
    {
        string[] lines = Lines(tree);
        int at = Array.FindIndex(lines, l => l.Trim().Trim('/').Equals(parent, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && lines.Skip(at + 1).TakeWhile(l => Depth(l) > Depth(lines[at])).Any(l => Depth(l) == Depth(lines[at]) + 1 && l.Trim().Trim('/').Equals(child, StringComparison.OrdinalIgnoreCase));

        static int Depth(string line) => (line.Length - line.TrimStart(' ').Length) / 2;
    }
}
