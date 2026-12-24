using System.Diagnostics;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Tests.Proposals;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.CodeHelp;

/// <summary>
/// Opt-in (MASWADDA_REAL_MODELS_DIR): diagrams of code by a real model, read by the app's bundled Mermaid (C11). Right means
/// that Mermaid can draw it and that it names what the code is about.
/// </summary>
[Trait("Category", "RealModels")]
public sealed class RealModelDiagramFromCodeTests(ITestOutputHelper output)
{
    private static readonly (string Name, string Language, string Code, string[] Names)[] Samples =
    [
        ("shapes", "C#", """
            public abstract class Shape
            {
                public string Name { get; set; }
                public abstract double Area();
            }

            public class Circle : Shape
            {
                public double Radius { get; set; }
                public override double Area() => Math.PI * Radius * Radius;
            }

            public class Rectangle : Shape
            {
                public double Width { get; set; }
                public double Height { get; set; }
                public override double Area() => Width * Height;
            }
            """, ["Shape", "Circle", "Rectangle"]),
        ("grade", "Python", """
            def grade(score):
                if score < 0 or score > 100:
                    return "invalid"
                if score >= 90:
                    return "A"
                elif score >= 75:
                    return "B"
                return "C"
            """, ["invalid", "90", "75"]),
        ("retry", "JavaScript", """
            async function load(url) {
              for (let attempt = 1; attempt <= 3; attempt++) {
                const response = await fetch(url);
                if (response.ok) {
                  return await response.json();
                }
              }
              throw new Error("failed after 3 attempts");
            }
            """, ["fetch"]),
        ("order", "C#", """
            // خدمة الطلبات
            public class OrderService
            {
                private readonly OrderRepository _orders;
                private readonly EmailSender _email;

                // يحفظ الطلب ثم يرسل رسالة إلى العميل
                public void Place(Order order)
                {
                    if (order.Items.Count == 0)
                    {
                        throw new InvalidOperationException("الطلب فارغ");
                    }

                    _orders.Save(order);
                    _email.Send(order.Customer);
                }
            }
            """, ["OrderService"])
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen2.5-Coder-7B")]
    [InlineData("Qwen3-8B")]
    public async Task Diagrams_CanBeDrawn(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model, AiModelSlot.CodeHelp);
        if (ai is null)
        {
            return;
        }

        int right = 0;
        int answered = 0;
        foreach ((string name, string language, string code, string[] names) in Samples)
        {
            var watch = Stopwatch.StartNew();
            AiResult<CodeHelpAnswer> result = await ai.Get<ICodeHelpPort>().DrawDiagramAsync(code, language);
            double seconds = watch.Elapsed.TotalSeconds;
            string text = result.Value?.Text ?? string.Empty;
            (bool drawn, string said) = result.IsSuccess ? await MermaidCheck.ParseAsync(text) : (false, result.Message!);
            bool good = drawn && names.All(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
            answered += result.IsSuccess ? 1 : 0;
            right += good ? 1 : 0;
            output.WriteLine($"{model} | {name} | {seconds:0.0} s | {(good ? "RIGHT" : drawn ? "DRAWN, but a name is missing" : "NOT DRAWN")} | {said.Split('\n')[0]}\n{text}");
        }

        output.WriteLine($"{model}: {right} of {Samples.Length} right");
        Assert.True(answered >= 3, $"{answered} of {Samples.Length} answered");
    }

    [Fact]
    public async Task TheCheck_ItselfWorks()
    {
        if (ProposalAi.RealModels is null)
        {
            return; // needs Node, as the other opt-in checks
        }

        Assert.True((await MermaidCheck.ParseAsync("flowchart TD\n A[\"نعم (x)\"] --> B")).Ran);
        Assert.False((await MermaidCheck.ParseAsync("flowchart TD\n A[foo(x)] --> ")).Ran);
    }
}
