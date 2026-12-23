using System.Globalization;
using System.Text;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Application.TestWriting;

/// <summary>
/// Prompts for the test writer's model calls: the test plan, one test file, and a fix of failing tests. Each fits the
/// local model's 4K context (about 7,000 characters of prompt, leaving room for a 2,048-token reply).
/// </summary>
public static class TestWriterPrompts
{
    private const int CodeContextChars = 3600;
    private const int ExistingFileChars = 5000;

    public static (string System, string User) Plan(CodeTaskPacket task, TestWriterAnalysis analysis, IReadOnlyList<string> criteria, string? feedback)
    {
        TestFrameworkInfo fw = analysis.Framework;
        string system =
            "You plan automated tests that check whether code meets a task's acceptance criteria. " +
            "Reply ONLY with the plan in this exact format, nothing else:\n" +
            "C1: <criterion 1 text>\n" +
            "  - <TestName> @ <test file path>: <what the test checks>\n" +
            "C2: <criterion 2 text>\n" +
            "  ! not testable: <why>\n" +
            "Rules: list every criterion, numbered as given. Give each testable criterion one to three test cases. " +
            $"Test files go under {fw.TestDirectory}/ named like {fw.FileNamePattern} ({fw.DisplayName}). " +
            "Never plan changes to product code, project files or configuration: only test files. " +
            "Mark a criterion not testable only when it needs a person's judgement. Test names follow " + NameStyle(fw) + ".";

        var user = new StringBuilder();
        user.Append("Task: ").AppendLine(string.IsNullOrWhiteSpace(task.Goal) ? "(no goal written)" : task.Goal.Trim());
        user.AppendLine("Acceptance criteria:");
        for (int i = 0; i < criteria.Count; i++)
        {
            user.Append('C').Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(": ").AppendLine(criteria[i].Trim());
        }

        user.AppendLine();
        user.Append("Test framework: ").Append(fw.DisplayName).Append(" (").Append(fw.Ecosystem).AppendLine(")");
        if (analysis.RelatedTests.Count > 0)
        {
            user.Append("Existing related tests: ").AppendLine(string.Join(", ", analysis.RelatedTests));
        }

        user.AppendLine();
        user.AppendLine("Code under test:");
        user.AppendLine(analysis.CodeContext(CodeContextChars));
        if (!string.IsNullOrWhiteSpace(feedback))
        {
            user.AppendLine().Append("Change the plan like this: ").AppendLine(feedback.Trim());
        }

        user.Append("Reply with the plan only.");
        return (system, user.ToString());
    }

    public static (string System, string User) WriteTestFile(
        CodeTaskPacket task,
        TestWriterAnalysis analysis,
        TestPlan plan,
        string filePath,
        string? existingContent,
        string? instruction)
    {
        TestFrameworkInfo fw = analysis.Framework;
        string system =
            $"You write {fw.DisplayName} tests in {fw.Language}. Reply ONLY with the complete test file {filePath} in one fenced code block. " +
            "Write tests, never product code: do not copy, change or re-implement the code under test, import it. " +
            "Use exactly the test names given. Each test checks one behaviour with a clear assertion. " +
            "Do not invent APIs that are not in the code shown.";

        var user = new StringBuilder();
        user.Append("Task: ").AppendLine(string.IsNullOrWhiteSpace(task.Goal) ? "(no goal written)" : task.Goal.Trim());
        user.Append("Framework: ").Append(fw.DisplayName).Append(". Conventions: ").AppendLine(string.Join("; ", fw.Conventions));
        if (fw.PackageName is { Length: > 0 } package)
        {
            user.Append("Project / package / module under test: ").AppendLine(package);
        }

        user.AppendLine();
        user.AppendLine($"Tests to write in {filePath}:");
        foreach (TestPlanCase testCase in plan.CasesIn(filePath))
        {
            string criteria = string.Join("; ", testCase.Criteria.Select(n => plan.Criteria.FirstOrDefault(c => c.Number == n) is { } c ? $"{c.Label} {c.Text}" : "C" + n));
            user.Append("- ").Append(testCase.Name).Append(": ").Append(string.IsNullOrWhiteSpace(testCase.Description) ? "checks the criterion" : testCase.Description.Trim())
                .Append(" (criterion: ").Append(criteria).AppendLine(")");
        }

        user.AppendLine();
        user.AppendLine("Code under test:");
        user.AppendLine(analysis.CodeContext(CodeContextChars));
        if (!string.IsNullOrWhiteSpace(analysis.ExampleTestExcerpt) && existingContent is null)
        {
            user.AppendLine("An existing test in this repository (follow its style, usings and namespace pattern):");
            user.AppendLine(Fenced(analysis.ExampleTestExcerpt, fw.Language));
        }

        if (existingContent is not null)
        {
            user.AppendLine($"The file exists; keep its tests and add the new ones. Current {filePath}:");
            user.AppendLine(Fenced(Cap(existingContent, ExistingFileChars), fw.Language));
        }

        if (!string.IsNullOrWhiteSpace(instruction))
        {
            user.Append("Also: ").AppendLine(instruction.Trim());
        }

        user.Append($"Reply with the complete {filePath} in one code block.");
        return (system, user.ToString());
    }

    public static (string System, string User) FixTests(
        CodeTaskPacket task,
        TestWriterAnalysis analysis,
        string filePath,
        string currentContent,
        IReadOnlyList<FailureDiagnosis> failures,
        string? instruction)
    {
        TestFrameworkInfo fw = analysis.Framework;
        string system =
            $"You fix failing {fw.DisplayName} tests in {fw.Language}. Change ONLY the test file {filePath}; never product code. " +
            "Keep every test name. Fix the test's own mistakes (compile errors, imports, setup, wrong API use). " +
            "If a test fails because the code under test is wrong, keep its expectation unchanged: that failure is the finding. " +
            "Reply ONLY with the complete corrected test file in one fenced code block.";

        var user = new StringBuilder();
        user.Append("Task: ").AppendLine(string.IsNullOrWhiteSpace(task.Goal) ? "(no goal written)" : task.Goal.Trim());
        user.AppendLine("Failures to fix:");
        foreach (FailureDiagnosis failure in failures.Take(8))
        {
            user.Append("- ").Append(failure.TestName).Append(" (").Append(TestVerdict.CauseLabel(failure.Cause)).Append("): ").AppendLine(Cap(failure.Message.Replace('\n', ' '), 400));
        }

        user.AppendLine();
        user.AppendLine("Code under test:");
        user.AppendLine(analysis.CodeContext(2400));
        user.AppendLine($"Current {filePath}:");
        user.AppendLine(Fenced(Cap(currentContent, ExistingFileChars), fw.Language));
        if (!string.IsNullOrWhiteSpace(instruction))
        {
            user.Append("Also: ").AppendLine(instruction.Trim());
        }

        user.Append($"Reply with the complete corrected {filePath} in one code block.");
        return (system, user.ToString());
    }

    /// <summary>The prompt typed into Claude Code for the review step (one line; never sent automatically).</summary>
    public static string ReviewPrompt(string bundleRelativePath) =>
        $"Review the TESTS described in {bundleRelativePath} against the task's acceptance criteria (the verdict and the test results are in it). " +
        "Fix problems in the test files only; never modify product code, project or configuration files. " +
        "If the product code does not meet a criterion, say so instead of changing it. Do not commit. Then summarise what you changed and why.";

    /// <summary>A minimal xUnit test project for a .NET repository without one (written without a model).</summary>
    public static string DotNetTestProject(TestFrameworkInfo framework)
    {
        ArgumentNullException.ThrowIfNull(framework);
        var xml = new StringBuilder();
        xml.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n\n");
        xml.Append("  <PropertyGroup>\n");
        xml.Append("    <TargetFramework>net10.0</TargetFramework>\n");
        xml.Append("    <Nullable>enable</Nullable>\n");
        xml.Append("    <ImplicitUsings>enable</ImplicitUsings>\n");
        xml.Append("    <IsPackable>false</IsPackable>\n");
        xml.Append("    <IsTestProject>true</IsTestProject>\n");
        xml.Append("  </PropertyGroup>\n\n");
        xml.Append("  <ItemGroup>\n");
        xml.Append("    <PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.12.0\" />\n");
        xml.Append("    <PackageReference Include=\"xunit\" Version=\"2.9.2\" />\n");
        xml.Append("    <PackageReference Include=\"xunit.runner.visualstudio\" Version=\"2.8.2\" />\n");
        xml.Append("  </ItemGroup>\n");
        if (framework.ProductProjectPath is { } product && framework.NewTestProjectPath is { } project)
        {
            string from = TestFrameworkDetector.DirectoryOf(project);
            int depth = from.Length == 0 ? 0 : from.Split('/').Length;
            string relative = (string.Concat(Enumerable.Repeat("../", depth)) + product).Replace('/', '\\');
            xml.Append("\n  <ItemGroup>\n");
            xml.Append("    <ProjectReference Include=\"").Append(relative).Append("\" />\n");
            xml.Append("  </ItemGroup>\n");
        }

        xml.Append("\n</Project>\n");
        return xml.ToString();
    }

    private static string NameStyle(TestFrameworkInfo fw) => fw.Language switch
    {
        "python" => "test_snake_case",
        "go" => "TestPascalCase",
        "rust" => "snake_case",
        "javascript" or "typescript" => "short lowercase sentences",
        _ => "Subject_Condition_Expectation"
    };

    private static string Fenced(string content, string language)
    {
        string fence = StagedWriterPrompts.Fence(content);
        return fence + language + "\n" + content.TrimEnd() + "\n" + fence;
    }

    private static string Cap(string text, int max) => text.Length <= max ? text : text[..max] + "\n…";
}
