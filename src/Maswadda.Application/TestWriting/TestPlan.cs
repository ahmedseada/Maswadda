using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.TestWriting;

/// <summary>One acceptance criterion in a test plan, numbered from 1 (C1, C2 …).</summary>
public sealed record TestPlanCriterion(int Number, string Text, bool IsTestable = true, string? NotTestableReason = null)
{
    public string Label => "C" + Number.ToString(CultureInfo.InvariantCulture);
}

/// <summary>One planned test: its name (the test method/function/title), what it checks, its file and the criteria it covers.</summary>
public sealed record TestPlanCase(string Name, string Description, string FilePath, IReadOnlyList<int> Criteria);

/// <summary>
/// The test plan the user edits and approves: every acceptance criterion with the test cases mapped to it (or why it
/// is not testable), and the file each case goes in.
/// </summary>
public sealed record TestPlan(IReadOnlyList<TestPlanCriterion> Criteria, IReadOnlyList<TestPlanCase> Cases)
{
    public static TestPlan Empty { get; } = new([], []);

    /// <summary>Test files in first-mention order.</summary>
    public IReadOnlyList<string> Files => Cases.Select(c => c.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyList<TestPlanCase> CasesFor(int criterion) => Cases.Where(c => c.Criteria.Contains(criterion)).ToList();

    public IReadOnlyList<TestPlanCase> CasesIn(string filePath) =>
        Cases.Where(c => c.FilePath.Equals(filePath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Criteria that are testable but have no test case.</summary>
    public IReadOnlyList<TestPlanCriterion> Uncovered => Criteria.Where(c => c.IsTestable && CasesFor(c.Number).Count == 0).ToList();

    /// <summary>The plan without the cases whose file <paramref name="keep"/> rejects.</summary>
    public TestPlan WhereFiles(Func<string, bool> keep) => this with { Cases = Cases.Where(c => keep(c.FilePath)).ToList() };
}

/// <summary>
/// The plan's text form, shown in an editable box and asked of the model (one parser for both):
/// <code>
/// C1: Adding two numbers returns their sum
///   - Add_ReturnsSum_ForTwoNumbers @ tests/Calc.Tests/CalculatorTests.cs: adds 2 and 3, expects 5
/// C2: The page looks good
///   ! not testable: visual judgement
/// </code>
/// A case listed under several criteria (same name and file) covers all of them.
/// </summary>
public static partial class TestPlanText
{
    public static string Render(TestPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var text = new StringBuilder();
        foreach (TestPlanCriterion criterion in plan.Criteria)
        {
            text.Append(criterion.Label).Append(": ").AppendLine(criterion.Text.Trim());
            if (!criterion.IsTestable)
            {
                text.Append("  ! not testable: ").AppendLine(string.IsNullOrWhiteSpace(criterion.NotTestableReason) ? "no reason given" : criterion.NotTestableReason.Trim());
                continue;
            }

            foreach (TestPlanCase testCase in plan.CasesFor(criterion.Number))
            {
                text.Append("  - ").Append(testCase.Name).Append(" @ ").Append(testCase.FilePath);
                if (!string.IsNullOrWhiteSpace(testCase.Description))
                {
                    text.Append(": ").Append(testCase.Description.Trim());
                }

                text.AppendLine();
            }
        }

        return text.ToString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>
    /// Parses the text form. <paramref name="knownCriteria"/> (the task's acceptance criteria) fills in criteria the text
    /// leaves out, so every criterion appears in the result. Lines that do not parse are reported in
    /// <paramref name="problems"/> and skipped.
    /// </summary>
    public static TestPlan Parse(string? text, IReadOnlyList<string> knownCriteria, List<string>? problems = null)
    {
        var criteria = new SortedDictionary<int, TestPlanCriterion>();
        var cases = new List<TestPlanCase>();
        int? current = null;
        foreach (string rawLine in (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim().Trim('`');
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith('#'))
            {
                continue;
            }

            Match header = CriterionHeader().Match(line);
            if (header.Success)
            {
                int number = int.Parse(header.Groups["n"].Value, CultureInfo.InvariantCulture);
                string criterionText = header.Groups["text"].Value.Trim();
                if (criterionText.Length == 0 && number - 1 < knownCriteria.Count)
                {
                    criterionText = knownCriteria[number - 1];
                }

                criteria[number] = new TestPlanCriterion(number, criterionText);
                current = number;
                continue;
            }

            Match notTestable = NotTestable().Match(line);
            if (notTestable.Success && current is int n1)
            {
                criteria[n1] = criteria[n1] with { IsTestable = false, NotTestableReason = notTestable.Groups["why"].Value.Trim().TrimStart(':').Trim() };
                continue;
            }

            Match testCase = CaseLine().Match(line);
            if (testCase.Success && current is int n2)
            {
                string name = testCase.Groups["name"].Value.Trim().Trim('`', '"', '\'');
                string? path = StagedPlanParser.NormalizePath(testCase.Groups["path"].Value.Trim().Trim('`', '"', '\''));
                if (name.Length == 0 || path is null)
                {
                    problems?.Add($"Skipped \"{line}\": a case needs \"- TestName @ path/to/file: what it checks\".");
                    continue;
                }

                TestPlanCase? existing = cases.FirstOrDefault(c => c.Name.Equals(name, StringComparison.Ordinal) && c.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    cases[cases.IndexOf(existing)] = existing with { Criteria = existing.Criteria.Append(n2).Distinct().ToList() };
                }
                else
                {
                    cases.Add(new TestPlanCase(name, testCase.Groups["desc"].Value.Trim(), path, [n2]));
                }

                continue;
            }

            problems?.Add(current is null
                ? $"Skipped \"{line}\": it comes before the first criterion (C1: …)."
                : $"Skipped \"{line}\": not a test case (- TestName @ path: …) or \"! not testable: reason\".");
        }

        for (int i = 0; i < knownCriteria.Count; i++)
        {
            int number = i + 1;
            if (!criteria.ContainsKey(number))
            {
                criteria[number] = new TestPlanCriterion(number, knownCriteria[i]);
            }
        }

        return new TestPlan(criteria.Values.ToList(), cases);
    }

    [GeneratedRegex(@"^(?:[-*•]\s*)?\**C(?<n>\d{1,3})\**\s*[:.)\-]\s*(?<text>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex CriterionHeader();

    [GeneratedRegex(@"^(?:[-*•!⚠]\s*)*not\s+testable\s*(?<why>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotTestable();

    [GeneratedRegex(@"^[-*•]\s*(?:\[(?<path>[^\]]+)\]\s*(?<name>[^:]+?)|(?<name>[^@:]+?)\s*@\s*(?<path>[^\s:]+))\s*(?::\s*(?<desc>.*))?$")]
    private static partial Regex CaseLine();
}

/// <summary>Model-free plans and plan repairs.</summary>
public static partial class TestPlanBuilder
{
    /// <summary>
    /// A plan without a model: one test per testable criterion, named from the criterion, in one test file named after
    /// the most relevant code file (or the task).
    /// </summary>
    public static TestPlan Default(IReadOnlyList<string> criteria, TestFrameworkInfo framework, string? subject)
    {
        ArgumentNullException.ThrowIfNull(framework);
        string file = framework.SuggestFilePath(string.IsNullOrWhiteSpace(subject) ? "Task" : subject);
        var planCriteria = new List<TestPlanCriterion>();
        var cases = new List<TestPlanCase>();
        for (int i = 0; i < criteria.Count; i++)
        {
            int number = i + 1;
            string text = criteria[i].Trim();
            string? why = NotTestableReason(text);
            planCriteria.Add(new TestPlanCriterion(number, text, why is null, why));
            if (why is null)
            {
                cases.Add(new TestPlanCase(TestName(text, framework, number), "Checks: " + text, file, [number]));
            }
        }

        return new TestPlan(planCriteria, cases);
    }

    /// <summary>
    /// Repairs a model's plan: criteria it left without a case get a default case (or stay not testable), paths that
    /// are not test files are dropped with a note.
    /// </summary>
    public static TestPlan Complete(TestPlan plan, TestFrameworkInfo framework, TestPathPolicy policy, string? subject, List<string> notes)
    {
        var cases = new List<TestPlanCase>();
        foreach (TestPlanCase testCase in plan.Cases)
        {
            if (policy.Explain(testCase.FilePath) is { } refused)
            {
                notes.Add("Refused: " + refused);
                continue;
            }

            cases.Add(testCase);
        }

        string file = cases.FirstOrDefault()?.FilePath ?? framework.SuggestFilePath(string.IsNullOrWhiteSpace(subject) ? "Task" : subject);

        // A model may call a checkable criterion "not testable"; only criteria that need a person's judgement stay so.
        var criteria = plan.Criteria.ToList();
        for (int i = 0; i < criteria.Count; i++)
        {
            TestPlanCriterion criterion = criteria[i];
            if (!criterion.IsTestable && NotTestableReason(criterion.Text) is null)
            {
                criteria[i] = criterion with { IsTestable = true, NotTestableReason = null };
                notes.Add($"The model marked {criterion.Label} not testable ({criterion.NotTestableReason}), but it can be checked by a test, so one was added. Remove it in the plan text if you agree with the model.");
            }
        }

        plan = plan with { Criteria = criteria };
        foreach (TestPlanCriterion criterion in plan.Criteria.Where(c => c.IsTestable))
        {
            if (!cases.Any(c => c.Criteria.Contains(criterion.Number)))
            {
                cases.Add(new TestPlanCase(TestName(criterion.Text, framework, criterion.Number), "Checks: " + criterion.Text, file, [criterion.Number]));
                notes.Add($"{criterion.Label} had no test; a default one was added in {file}.");
            }
        }

        return plan with { Cases = cases };
    }

    /// <summary>
    /// Test names that are not valid identifiers in the framework's language (e.g. "Add(2, 3)" from a small model) are
    /// rewritten in the framework's style; each rewrite is noted. JavaScript/TypeScript titles may be free text.
    /// </summary>
    public static TestPlan NormalizeNames(TestPlan plan, TestFrameworkInfo framework, List<string> notes)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(framework);
        if (framework.Language is "javascript" or "typescript")
        {
            return plan;
        }

        var cases = new List<TestPlanCase>();
        foreach (TestPlanCase testCase in plan.Cases)
        {
            if (Identifier().IsMatch(testCase.Name))
            {
                cases.Add(testCase);
                continue;
            }

            string name = TestName(testCase.Name, framework, testCase.Criteria.FirstOrDefault());
            string unique = name;
            for (int i = 2; cases.Any(c => c.Name == unique && c.FilePath.Equals(testCase.FilePath, StringComparison.OrdinalIgnoreCase)); i++)
            {
                unique = name + "_" + i.ToString(CultureInfo.InvariantCulture);
            }

            notes.Add($"Test name \"{testCase.Name}\" is not a valid {framework.Language} name; it is \"{unique}\" now.");
            cases.Add(testCase with { Name = unique, Description = string.IsNullOrWhiteSpace(testCase.Description) ? testCase.Name : testCase.Description });
        }

        return plan with { Cases = cases };
    }

    /// <summary>Why a criterion cannot be checked by an automated test (visual, subjective or manual), or null.</summary>
    public static string? NotTestableReason(string criterion)
    {
        Match match = SubjectiveWords().Match(criterion);
        return match.Success ? $"\"{match.Value}\" needs a person's judgement, not an automated test." : null;
    }

    /// <summary>A test name in the framework's style built from a criterion, e.g. Returns_sum_for_two_numbers / test_returns_sum.</summary>
    public static string TestName(string criterion, TestFrameworkInfo framework, int number)
    {
        string[] words = Words().Matches(criterion).Select(m => m.Value).Where(w => w.Length > 0).Take(8).ToArray();
        if (words.Length == 0)
        {
            words = ["criterion", number.ToString(CultureInfo.InvariantCulture)];
        }

        return framework.Language switch
        {
            "python" => "test_" + string.Join('_', words).ToLowerInvariant(),
            "go" => "Test" + string.Concat(words.Select(Capitalize)),
            "rust" => string.Join('_', words).ToLowerInvariant(),
            "javascript" or "typescript" => string.Join(' ', words).ToLowerInvariant(),
            _ => string.Join('_', words.Select((w, i) => i == 0 ? Capitalize(w) : w.ToLowerInvariant()))
        };
    }

    private static string Capitalize(string word) => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();

    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\b(looks? (?:good|nice|clean|right)|beautiful|intuitive|user[- ]friendly|feels?|pleasant|appealing|elegant|easy to use|visually)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SubjectiveWords();
}
