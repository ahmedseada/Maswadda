using System.Diagnostics;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Tests.Proposals;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.CodeHelp;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): programs improved by a real model, then compiled and run; they must still print the same (C14).</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelImproveCodeTests(ITestOutputHelper output)
{
    private static readonly (string Name, string Language, bool DocComments, string Code, string Printed)[] Programs =
    [
        ("leap years", "C#", false, """
            using System;

            foreach (int y in new[] { 1900, 2000, 2023, 2024 })
            {
                Console.WriteLine(y + " " + Check(y));
            }

            static bool Check(int y)
            {
                bool r = false;
                if (y % 4 == 0)
                {
                    if (y % 100 == 0)
                    {
                        if (y % 400 == 0)
                        {
                            r = true;
                        }
                        else
                        {
                            r = false;
                        }
                    }
                    else
                    {
                        r = true;
                    }
                }

                return r;
            }
            """, "1900 False\n2000 True\n2023 False\n2024 True"),
        ("prices", "C#", true, """
            using System;
            using System.Collections.Generic;

            // يحسب إجمالي الفاتورة مع الخصم
            var list = new List<int> { 120, 80, 40 };
            var t = 0;
            for (int i = 0; i < list.Count; i++)
            {
                t = t + list[i];
            }

            Console.WriteLine("الإجمالي: " + t);
            Console.WriteLine(Shop.Discount(t));
            Console.WriteLine(Shop.Discount(90));
            Console.WriteLine(Shop.Discount(-5));

            public static class Shop
            {
                public static int Discount(int total)
                {
                    if (total < 0)
                    {
                        return 0;
                    }
                    else
                    {
                        if (total >= 200)
                        {
                            return total - total / 10;
                        }
                        else
                        {
                            return total;
                        }
                    }
                }
            }
            """, "الإجمالي: 240\n216\n90\n0"),
        ("text statistics", "C#", false, """
            using System;
            using System.Collections.Generic;

            string s = "to be or not to be";
            Dictionary<char, int> d = new Dictionary<char, int>();
            foreach (char c in s)
            {
                if (c != ' ')
                {
                    if (d.ContainsKey(c) == true)
                    {
                        d[c] = d[c] + 1;
                    }
                    else
                    {
                        d.Add(c, 1);
                    }
                }
            }

            string best = "";
            int max = 0;
            foreach (KeyValuePair<char, int> p in d)
            {
                if (p.Value > max)
                {
                    max = p.Value;
                    best = p.Key.ToString();
                }
            }

            Console.WriteLine(best + "=" + max);
            Console.WriteLine(d.Count);
            """, "o=4\n6"),
        ("queue", "Python", true, """
            class Queue:
                def __init__(self):
                    self.items = []

                def add(self, x):
                    self.items = self.items + [x]

                def take(self):
                    if len(self.items) == 0:
                        return None
                    else:
                        x = self.items[0]
                        self.items = self.items[1:len(self.items)]
                        return x

            q = Queue()
            q.add("a")
            q.add("b")
            print(q.take())
            print(q.take())
            print(q.take())
            """, "a\nb\nNone")
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen2.5-Coder-7B")]
    [InlineData("Qwen3-8B")]
    public async Task ImprovedPrograms_StillPrintTheSame(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model, AiModelSlot.CodeHelp);
        if (ai is null)
        {
            return;
        }

        int right = 0;
        int answered = 0;
        foreach ((string name, string language, bool docComments, string code, string printed) in Programs)
        {
            var watch = Stopwatch.StartNew();
            AiResult<CodeHelpAnswer> result = await ai.Get<ICodeHelpPort>().ImproveAsync(code, language, docComments);
            double seconds = watch.Elapsed.TotalSeconds;
            string text = result.Value?.Text ?? string.Empty;
            (bool ran, string shown) = result.IsSuccess ? await ProgramRun.RunAsync(language, text) : (false, result.Message!);
            bool same = ran && shown == printed;
            answered += result.IsSuccess ? 1 : 0;
            right += same ? 1 : 0;
            string documented = !docComments ? string.Empty : text.Contains(language == "C#" ? "/// <summary>" : "\"\"\"", StringComparison.Ordinal) ? " | doc comments added" : " | NO doc comments";
            output.WriteLine($"{model} | {name}: {language} | {seconds:0.0} s | {(same ? "SAME OUTPUT" : "BROKEN")}{(text == code ? " | unchanged" : string.Empty)}{documented}\n{text}");
            if (!same)
            {
                output.WriteLine($"--- printed:\n{shown}");
            }
        }

        output.WriteLine($"{model}: {right} of {Programs.Length} still print the same");
        Assert.True(answered >= 3, $"{answered} of {Programs.Length} answered");
    }

    [Fact]
    public async Task ThePrograms_PrintWhatTheTestExpects()
    {
        if (ProposalAi.RealModels is null)
        {
            return; // compiles and runs programs, as the other opt-in checks
        }

        foreach ((string name, string language, _, string code, string printed) in Programs)
        {
            (bool ran, string shown) = await ProgramRun.RunAsync(language, code);
            Assert.Equal((name, true, printed), (name, ran, shown));
        }
    }
}
