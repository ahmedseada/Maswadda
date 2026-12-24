using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.App.StagedWriting;
using Maswadda.App.ViewModels;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.TestWriting;
using Maswadda.Application.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.App.TestWriting;

/// <summary>One criterion's verdict row (✔ / ✖ / ⚠ with evidence).</summary>
public sealed record CriterionVerdictRow(string Glyph, string Label, string Text, string KindLabel, string Explanation, string Evidence)
{
    public bool HasEvidence => Evidence.Length > 0;
}

/// <summary>One failure's diagnosis row (test bug or code problem).</summary>
public sealed record FailureRow(string TestName, string Cause, string Explanation);

/// <summary>One iteration log row.</summary>
public sealed record IterationRow(string Text);

/// <summary>
/// The test writer's section in the staged-changes window: what was read (framework, code under test), the editable
/// test plan, the run verdict per criterion with evidence and diagnoses, and the iteration buttons (Fix failing tests,
/// Run again, Discard fix). Every button is one user action on agent J's session; nothing runs on its own.
/// </summary>
public sealed class TestWriterPanelViewModel : ObservableObject, IStagedExecutorPanel
{
    private readonly StagedChangesViewModel _host;
    private readonly TestWriterExecutor _executor;
    private readonly List<INotifyCanExecute> _commands = [];
    private CodeTaskExecutionSession? _session;
    private string _planText = string.Empty;
    private string _lastRenderedPlan = string.Empty;
    private bool _planEdited;
    private bool _settingPlan;
    private string _frameworkText = "Propose a plan to read the code (read-only) and detect the test framework.";
    private string _codeSummary = string.Empty;
    private string _planNotes = string.Empty;
    private string _verdictHeadline = string.Empty;
    private string _iterationSummary = string.Empty;
    private string _refusedText = string.Empty;
    private bool _hasPendingFix;
    private bool _hasFixableFailures;
    private bool _hasVerdict;
    private bool _hasPlan;

    public TestWriterPanelViewModel(StagedChangesViewModel host, TestWriterExecutor executor)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        UseEditedPlanCommand = Track(new AsyncRelayCommand(UseEditedPlanAsync, () => IsPlanStage && !IsBusy && PlanText.Trim().Length > 0));
        FixTestsCommand = Track(new AsyncRelayCommand(
            () => _host.RunPanelActionAsync(s => s.RedoStepAsync(TestWriterExecutor.FixTestsCommand)),
            () => IsRunStageAwaiting && !HasPendingFix && HasFixableFailures));
        RunAgainCommand = Track(new AsyncRelayCommand(
            () => _host.RunPanelActionAsync(s => s.RedoStepAsync(TestWriterExecutor.RunAgainCommand)),
            () => IsRunStageAwaiting));
        DiscardFixCommand = Track(new AsyncRelayCommand(
            () => _host.RunPanelActionAsync(s => s.RedoStepAsync(TestWriterExecutor.DiscardFixCommand)),
            () => IsRunStageAwaiting && HasPendingFix));
        ResetPlanTextCommand = Track(new RelayCommand(() => SetPlanText(_lastRenderedPlan), () => _planEdited));
    }

    public string Intro =>
        "Read the code (read-only) → a test plan per acceptance criterion (edit it) → tests written file by file in an isolated staging copy (approve each diff) → Run in the sandbox when you click → fix the TESTS on request → a verdict per criterion → optional Claude Code review → Apply writes only test files.";

    /// <summary>The model that writes the tests, and where Idrak would put it.</summary>
    public string? DescribeReadiness(AiModelReadiness? readiness) => StagedChangesViewModel.ReadinessLine(readiness) is not { } line
        ? "No local AI is set up: the plan comes from the task's criteria, and you or Claude Code write the tests."
        : readiness!.Placement is { } placement ? $"{line}{Environment.NewLine}{placement.Summary}" : line;

    public string RecordTitlePrefix => "Tests";

    /// <summary>The verdict per criterion and the iteration log, added to the record card (the evidence stays on the pad).</summary>
    public string? RecordAppendix
    {
        get
        {
            TestWriterSnapshot? snapshot = _session is null ? null : _executor.StateFor(_session.Request);
            if (snapshot is null)
            {
                return null;
            }

            var md = new System.Text.StringBuilder();
            md.AppendLine("## Test plan");
            md.AppendLine("```text");
            md.AppendLine(snapshot.PlanText.TrimEnd());
            md.AppendLine("```");
            md.AppendLine();
            md.AppendLine(snapshot.Verdict?.ToMarkdown() ?? "## Verdict per acceptance criterion\nThe tests were not run.");
            if (snapshot.Iterations.Count > 0)
            {
                md.AppendLine();
                md.AppendLine("## Iterations");
                foreach (TestIteration iteration in snapshot.Iterations)
                {
                    md.Append("- ").Append(iteration.Number).Append(". ").Append(iteration.Kind).Append(" (").Append(iteration.Status).Append("): ").AppendLine(iteration.Summary);
                }
            }

            return md.ToString();
        }
    }

    public ObservableCollection<CriterionVerdictRow> Verdicts { get; } = [];

    public ObservableCollection<FailureRow> Failures { get; } = [];

    public ObservableCollection<IterationRow> Iterations { get; } = [];

    /// <summary>Uses the edited plan text (parsed without a model; non-test files are refused).</summary>
    public ICommand UseEditedPlanCommand { get; }

    /// <summary>Asks the model to fix the failing TESTS (test bugs and unclear failures); shows a diff, runs nothing.</summary>
    public ICommand FixTestsCommand { get; }

    /// <summary>Approves the proposed fix (if any) and runs the tests again in the sandbox.</summary>
    public ICommand RunAgainCommand { get; }

    /// <summary>Puts the files the proposed fix changed back.</summary>
    public ICommand DiscardFixCommand { get; }

    public ICommand ResetPlanTextCommand { get; }

    public string FrameworkText
    {
        get => _frameworkText;
        private set => SetProperty(ref _frameworkText, value);
    }

    /// <summary>What the codebase reading found: framework evidence and the code under test (read-only).</summary>
    public string CodeSummary
    {
        get => _codeSummary;
        private set => SetProperty(ref _codeSummary, value);
    }

    /// <summary>The plan in its text form; editable while the plan waits for approval.</summary>
    public string PlanText
    {
        get => _planText;
        set
        {
            if (SetProperty(ref _planText, value ?? string.Empty) && !_settingPlan)
            {
                _planEdited = !string.Equals(_planText, _lastRenderedPlan, StringComparison.Ordinal);
                OnPropertyChanged(nameof(IsPlanEdited));
                RefreshCommands();
            }
        }
    }

    public bool IsPlanEdited => _planEdited;

    public bool HasPlan
    {
        get => _hasPlan;
        private set => SetProperty(ref _hasPlan, value);
    }

    public string PlanNotes
    {
        get => _planNotes;
        private set => SetProperty(ref _planNotes, value);
    }

    public string VerdictHeadline
    {
        get => _verdictHeadline;
        private set => SetProperty(ref _verdictHeadline, value);
    }

    public bool HasVerdict
    {
        get => _hasVerdict;
        private set => SetProperty(ref _hasVerdict, value);
    }

    /// <summary>The last run has failures the test writer may fix (test bugs or unclear ones; never code defects).</summary>
    public bool HasFixableFailures
    {
        get => _hasFixableFailures;
        private set => SetProperty(ref _hasFixableFailures, value);
    }

    public bool HasPendingFix
    {
        get => _hasPendingFix;
        private set => SetProperty(ref _hasPendingFix, value);
    }

    public string IterationSummary
    {
        get => _iterationSummary;
        private set => SetProperty(ref _iterationSummary, value);
    }

    public string RefusedText
    {
        get => _refusedText;
        private set => SetProperty(ref _refusedText, value);
    }

    /// <summary>The plan text box is editable only while the plan waits for approval.</summary>
    public bool IsPlanStage => _session?.State == CodeTaskSessionState.AwaitingPlanApproval;

    public bool IsPlanReadOnly => !IsPlanStage;

    /// <summary>The current step is a run step waiting for the user (iteration buttons apply).</summary>
    public bool IsRunStageAwaiting => !IsBusy && _session is { State: CodeTaskSessionState.AwaitingStepApproval, CurrentStep.Kind: CodeTaskStepKind.Validate };

    private bool IsBusy => _session?.IsBusy == true;

    public void OnExecutionChanged(CodeTaskExecutionSession? session)
    {
        _session = session;
        TestWriterSnapshot? snapshot = session is null ? null : _executor.StateFor(session.Request);
        if (snapshot?.Analysis is { } analysis)
        {
            FrameworkText = analysis.Framework.Headline;
            CodeSummary = analysis.Summary;
        }

        HasPlan = snapshot is { Plan.Cases.Count: > 0 } || snapshot is { Plan.Criteria.Count: > 0 };
        if (snapshot is not null && !string.Equals(snapshot.PlanText, _lastRenderedPlan, StringComparison.Ordinal))
        {
            _lastRenderedPlan = snapshot.PlanText;
            SetPlanText(snapshot.PlanText);
        }

        PlanNotes = snapshot is null || snapshot.PlanNotes.Count == 0 ? string.Empty : string.Join(Environment.NewLine, snapshot.PlanNotes.Select(n => "• " + n));
        Verdicts.Clear();
        Failures.Clear();
        if (snapshot?.Verdict is { } verdict)
        {
            foreach (TestCriterionVerdict row in verdict.Criteria)
            {
                Verdicts.Add(new CriterionVerdictRow(row.Glyph, row.Criterion.Label, row.Criterion.Text, row.KindLabel, row.Explanation, string.Join(Environment.NewLine, row.Evidence.Take(6))));
            }

            foreach (FailureDiagnosis diagnosis in verdict.Diagnoses)
            {
                Failures.Add(new FailureRow(diagnosis.TestName, TestVerdict.CauseLabel(diagnosis.Cause), diagnosis.Explanation));
            }

            VerdictHeadline = verdict.Headline;
        }
        else
        {
            VerdictHeadline = snapshot is null ? string.Empty : "Not run yet: the verdict appears after \"Run the tests\".";
        }

        HasVerdict = snapshot?.Verdict is not null;
        HasFixableFailures = snapshot?.Verdict is { FixableByTests.Count: > 0 };
        HasPendingFix = snapshot?.HasPendingFix == true;
        Iterations.Clear();
        foreach (TestIteration iteration in snapshot?.Iterations ?? [])
        {
            string status = iteration.Status switch
            {
                TestIterationStatus.Proposed => "proposed, waiting for you",
                TestIterationStatus.Accepted => "accepted (run)",
                TestIterationStatus.Discarded => "discarded",
                _ => "done"
            };
            Iterations.Add(new IterationRow($"{iteration.Number}. {(iteration.Kind == TestIterationKind.Run ? "Run" : "Fix")} · {status} · {iteration.At:HH:mm:ss} · {iteration.Summary}"));
        }

        IterationSummary = snapshot is null || snapshot.Iterations.Count == 0
            ? string.Empty
            : $"Runs: {snapshot.RunCount} · fix proposals: {snapshot.FixCount} ({snapshot.Iterations.Count(i => i.Status == TestIterationStatus.Accepted)} accepted, {snapshot.Iterations.Count(i => i.Status == TestIterationStatus.Discarded)} discarded)";
        RefusedText = snapshot is null || snapshot.RefusedPaths.Count == 0
            ? string.Empty
            : "Refused (product code is never modified):" + Environment.NewLine + string.Join(Environment.NewLine, snapshot.RefusedPaths.Select(r => "• " + r));
        OnPropertyChanged(nameof(IsPlanStage));
        OnPropertyChanged(nameof(IsPlanReadOnly));
        OnPropertyChanged(nameof(IsRunStageAwaiting));
        RefreshCommands();
    }

    private async Task UseEditedPlanAsync()
    {
        string text = PlanText;
        await _host.RunPanelActionAsync(s => s.PlanAsync(TestWriterExecutor.EditedPlanPrefix + Environment.NewLine + text));
    }

    private void SetPlanText(string text)
    {
        _settingPlan = true;
        try
        {
            PlanText = text;
            _planEdited = false;
            OnPropertyChanged(nameof(IsPlanEdited));
        }
        finally
        {
            _settingPlan = false;
        }

        RefreshCommands();
    }

    private T Track<T>(T command) where T : INotifyCanExecute
    {
        _commands.Add(command);
        return command;
    }

    private void RefreshCommands()
    {
        foreach (INotifyCanExecute command in _commands)
        {
            command.NotifyCanExecuteChanged();
        }
    }
}

/// <summary>Creates the test writer's panel for windows that drive the test writer.</summary>
public sealed class TestWriterPanelFactory(TestWriterExecutor executor) : IStagedExecutorPanelFactory
{
    public string ExecutorId => TestWriterExecutor.ExecutorId;

    public IStagedExecutorPanel Create(StagedChangesViewModel host) => new TestWriterPanelViewModel(host, executor);
}

public static class TestWriterServiceCollectionExtensions
{
    /// <summary>
    /// Registers agent Q's test writer as a second staged <see cref="ICodeTaskExecutor"/> beside agent P's code writer
    /// (the Checker panel and the card menus list both), with its panel in the staged-changes window. Staging copies come
    /// from L's <see cref="IIsolatedWorkspaceFactory"/>, runs from L's validation runner, models from J's
    /// <see cref="ICodeCheckModelPort"/> (Large tier by default).
    /// </summary>
    public static IServiceCollection AddMaswaddaTestWriter(this IServiceCollection services)
    {
        services.TryAddSingleton<ICodeSearchIndexFactory, SymbolFileIndexFactory>();
        services.AddSingleton(sp => new TestWriterExecutor(
            sp.GetRequiredService<IIsolatedWorkspaceFactory>(),
            sp.GetRequiredService<ICodeSearchIndexFactory>(),
            sp.GetService<ICodeCheckModelPort>(),
            sp.GetService<Application.Validation.IValidationRunner>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICodeTaskExecutor, TestWriterExecutor>(sp => sp.GetRequiredService<TestWriterExecutor>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStagedCodeTaskExecutor, TestWriterExecutor>(sp => sp.GetRequiredService<TestWriterExecutor>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStagedExecutorPanelFactory, TestWriterPanelFactory>());
        return services;
    }
}
