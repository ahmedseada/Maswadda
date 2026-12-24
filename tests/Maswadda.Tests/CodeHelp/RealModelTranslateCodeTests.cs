using System.Diagnostics;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Tests.Proposals;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.CodeHelp;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): small programs translated by a real model, then run; both must print the same (C10).</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelTranslateCodeTests(ITestOutputHelper output)
{
    private static readonly (string Name, string From, string To, string Code, string Printed)[] Programs =
    [
        ("primes", "Python", "C#", """
            def primes(limit):
                # كل الأعداد الأولية حتى الحد
                found = []
                for n in range(2, limit + 1):
                    if all(n % p != 0 for p in found):
                        found.append(n)
                return found

            print(primes(30))
            print("المجموع", sum(primes(30)))
            """, "[2, 3, 5, 7, 11, 13, 17, 19, 23, 29]\nالمجموع 129"),
        ("words", "C#", "Python", """
            using System;
            using System.Collections.Generic;
            using System.Linq;

            string text = "the cat and the dog and the bird";
            var counts = new Dictionary<string, int>();
            foreach (string word in text.Split(' '))
            {
                counts[word] = counts.TryGetValue(word, out int n) ? n + 1 : 1;
            }

            foreach (var pair in counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key))
            {
                Console.WriteLine($"{pair.Key}: {pair.Value}");
            }
            """, "the: 3\nand: 2\nbird: 1\ncat: 1\ndog: 1"),
        ("account", "C#", "JavaScript", """
            using System;

            var account = new Account("Sara", 100);
            account.Deposit(50);
            Console.WriteLine(account.Withdraw(200));
            Console.WriteLine(account.Withdraw(120));
            Console.WriteLine($"{account.Owner} has {account.Balance}");

            class Account
            {
                public string Owner { get; }
                public int Balance { get; private set; }

                public Account(string owner, int balance)
                {
                    Owner = owner;
                    Balance = balance;
                }

                public void Deposit(int amount) => Balance += amount;

                public bool Withdraw(int amount)
                {
                    if (amount > Balance)
                    {
                        return false;
                    }

                    Balance -= amount;
                    return true;
                }
            }
            """, "false\ntrue\nsara has 30"),
        ("binary search", "JavaScript", "C#", """
            function search(list, wanted) {
              let low = 0;
              let high = list.length - 1;
              while (low <= high) {
                const middle = Math.floor((low + high) / 2);
                if (list[middle] === wanted) return middle;
                if (list[middle] < wanted) low = middle + 1;
                else high = middle - 1;
              }
              return -1;
            }

            const numbers = [1, 3, 5, 8, 13, 21, 34];
            console.log(search(numbers, 13));
            console.log(search(numbers, 4));
            console.log(numbers.map(n => search(numbers, n)).join(","));
            """, "4\n-1\n0,1,2,3,4,5,6")
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen2.5-Coder-7B")]
    [InlineData("Qwen3-8B")]
    public async Task TranslatedPrograms_PrintTheSame(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model, AiModelSlot.CodeHelp);
        if (ai is null)
        {
            return;
        }

        int right = 0;
        int answered = 0;
        foreach ((string name, string from, string to, string code, string printed) in Programs)
        {
            var watch = Stopwatch.StartNew();
            AiResult<CodeHelpAnswer> result = await ai.Get<ICodeHelpPort>().TranslateAsync(code, from, to);
            double seconds = watch.Elapsed.TotalSeconds;
            (bool ran, string shown) = result.IsSuccess ? await ProgramRun.RunAsync(to, result.Value!.Text) : (false, result.Message!);
            bool same = ran && string.Equals(shown, printed, StringComparison.OrdinalIgnoreCase); // C# prints "True"
            answered += result.IsSuccess ? 1 : 0;
            right += same ? 1 : 0;
            output.WriteLine($"{model} | {name}: {from} to {to} | {seconds:0.0} s | {(same ? "RIGHT" : "WRONG")}");
            if (!same)
            {
                output.WriteLine($"{result.Value?.Text}\n--- printed:\n{shown}");
            }
        }

        output.WriteLine($"{model}: {right} of {Programs.Length} right");
        Assert.True(answered >= 3, $"{answered} of {Programs.Length} programs were translated");
    }
}
