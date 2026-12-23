using System.Diagnostics;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Infrastructure.Ai;

/// <summary>Pure-.NET fallback token counter when no Idrak model tokenizer is loaded (L1.06).</summary>
public sealed class HeuristicTokenCounterService : ITokenCounterPort
{
    public TokenBudgetEstimate EstimateTokens(IReadOnlyList<string> texts) =>
        TokenBudgetEstimator.Estimate(texts);
}

/// <summary>Basic fallback C# brace/parenthesis syntax checker when Roslyn via Idrak is not wired (L1.12).</summary>
public sealed class BasicCodeSyntaxVerifier : ICodeSyntaxVerifierPort
{
    public CodeSyntaxCheckResult VerifyCSharpSyntax(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return new CodeSyntaxCheckResult(true, 0, 0, "Empty snippet", [], []);
        }

        int braces = 0;
        int parens = 0;
        int line = 1;
        foreach (char ch in code)
        {
            if (ch == '\n')
            {
                line++;
            }
            else if (ch == '{')
            {
                braces++;
            }
            else if (ch == '}')
            {
                braces--;
            }
            else if (ch == '(')
            {
                parens++;
            }
            else if (ch == ')')
            {
                parens--;
            }
        }

        var diags = new List<CodeDiagnostic>();
        if (braces != 0)
        {
            diags.Add(new CodeDiagnostic(line, 1, "Error", "CS1513", "Unbalanced curly braces '{' / '}'."));
        }

        if (parens != 0)
        {
            diags.Add(new CodeDiagnostic(line, 1, "Error", "CS1026", "Unbalanced parentheses '(' / ')'."));
        }

        string summary = diags.Count == 0
            ? "Basic syntax check OK"
            : $"{diags.Count} syntax issue(s): {diags[0].Message}";

        return new CodeSyntaxCheckResult(diags.Count == 0, diags.Count, 0, summary, diags, []);
    }
}

/// <summary>CPU-only fallback device catalog when Idrak.Gpu is not wired (L1.13).</summary>
public sealed class CpuOnlyDeviceCatalog : IComputeDeviceCatalogPort
{
    public IReadOnlyList<DetectedComputeDevice> GetDetectedDevices() =>
    [
        new DetectedComputeDevice("cpu", "cpu", "CPU", Environment.ProcessorCount + " logical cores", null, true)
    ];

    public string DescribeWorkloadDevice(IdrakWorkloadKind workload) => "CPU (SIMD)";
}

/// <summary>Process-level fallback telemetry provider when Idrak telemetry is not wired (L1.14).</summary>
public sealed class ProcessHardwareTelemetryService : IHardwareTelemetryPort
{
    private double _lastTokPerSec;

    public event Action<HardwareTelemetrySnapshot>? SnapshotChanged;

    public HardwareTelemetrySnapshot GetSnapshot()
    {
        long workingSet = 0;
        try
        {
            workingSet = Process.GetCurrentProcess().WorkingSet64;
        }
        catch
        {
            // Ignore process query issues in restricted environments.
        }

        return new HardwareTelemetrySnapshot(
            "CPU",
            $"{Environment.ProcessorCount}T Host",
            workingSet,
            null,
            _lastTokPerSec,
            0,
            DateTimeOffset.UtcNow);
    }

    public void RecordGenerationMetrics(double tokensPerSecond, string? modelName = null)
    {
        _lastTokPerSec = Math.Max(0, tokensPerSecond);
        SnapshotChanged?.Invoke(GetSnapshot());
    }
}
