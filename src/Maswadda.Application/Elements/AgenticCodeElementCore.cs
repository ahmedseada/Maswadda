using System.Text;
using Maswadda.Application.AgenticCode;

namespace Maswadda.Application.Elements;

/// <summary>Stored data of an Agentic Code card: what was asked, the choices and a short account of the last run. Never files, their differences or secrets.</summary>
public sealed class AgenticCodeElementData
{
    public string Job { get; set; } = string.Empty;

    /// <summary>Null for the project folder of the pad.</summary>
    public string? Folder { get; set; }

    /// <summary>The installed model that does the job; null for the user's own agent.</summary>
    public string? ModelPath { get; set; }

    /// <summary>What <see cref="ModelPath"/> is called.</summary>
    public string? ModelName { get; set; }

    /// <summary>The last steps of the last run.</summary>
    public List<CodeStep> Steps { get; set; } = [];

    public CodeRunSummary? LastRun { get; set; }
}

/// <summary>A job for a coding agent and how its last run went.</summary>
public sealed class AgenticCodeElementCore : ElementCoreBase<AgenticCodeElementData>
{
    public const int MaxJob = CodeJobPrompt.MaxPart;

    /// <summary>Steps that are stored.</summary>
    public const int MaxSteps = 40;

    public AgenticCodeElementCore(AgenticCodeElementData? data = null)
        : base(data ?? new AgenticCodeElementData())
    {
        Data.Job ??= string.Empty;
        Data.Job = Data.Job.Length > MaxJob ? Data.Job[..MaxJob] : Data.Job;
        Data.Folder = string.IsNullOrWhiteSpace(Data.Folder) ? null : Data.Folder.Trim();
        Data.ModelPath = string.IsNullOrWhiteSpace(Data.ModelPath) ? null : Data.ModelPath;
        Data.Steps = [.. (Data.Steps ?? []).Where(s => s is { Text: not null }).TakeLast(MaxSteps)];
    }

    public static AgenticCodeElementCore Load(string? stored) =>
        new(LoadData(stored, () => new AgenticCodeElementData(), text => new AgenticCodeElementData { Job = text }));

    public string Job => Data.Job.Trim();

    public bool IsEmpty => Job.Length == 0 && Data.LastRun is null;

    /// <summary>Keeps a short account of a run.</summary>
    public void SetRun(IEnumerable<CodeStep> steps, CodeRunSummary? result)
    {
        Data.Steps = [.. steps.TakeLast(MaxSteps)];
        Data.LastRun = result;
    }

    public override string ToPlainText()
    {
        var text = new StringBuilder(Job);
        if (Data.LastRun is { } result)
        {
            text.Append("\n\n").Append(result.Line);
            foreach (CodeFileSummary file in result.Files)
            {
                text.Append("\n- ").Append(file.Path).Append(' ').Append(file.Counts);
            }
        }

        return text.ToString().Trim();
    }
}
