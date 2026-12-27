using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.RequestChains;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>
/// Runs the chain of a Request Chain card, without a window: for its Run button, for a hook, and for whoever measures it.
/// <para>
/// <see cref="PlanAsync"/> once, then <see cref="NewRun"/> for each run. A run refuses a plan that the user did not allow on the card
/// (<see cref="AllowAsync"/>), so nobody gets past that question. A hook also needs its own yes and never allows a chain.
/// </para>
/// </summary>
public sealed class RequestChainRunner(IApiRequestPort http, IApiSecretStore secrets, ICanvasItemRepository cards, CommandApprovals approvals, IVariableResolver? variables = null) : ICardRunner
{
    public CanvasItemType CardType => CanvasItemType.RequestChain;

    /// <summary>How a step waits before it asks again; a test does not wait.</summary>
    public Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    /// <summary>Reads the chain, its API Request cards and the variables, and checks every request. Nothing is sent.</summary>
    /// <exception cref="ApiRequestException">There is nothing to run; the message is for the user. A step that can't be sent is in <see cref="ChainPlan.Problem"/>.</exception>
    public async Task<ChainPlan> PlanAsync(CanvasItem card, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        ChainData data = RequestChainElementCore.Load(card.TextContent).Data;
        try
        {
            List<PlannedStep> steps = [];
            Dictionary<string, int> kept = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < data.Steps.Count; i++)
            {
                ChainStep step = data.Steps[i];
                if (!step.On)
                {
                    continue;
                }

                CanvasItem? request = null;
                if (step.Card is { } id)
                {
                    request = await cards.GetByIdAsync(id, ct).ConfigureAwait(false);
                    if (request is not { ItemType: CanvasItemType.ApiRequest } || request.BoardId != card.BoardId)
                    {
                        throw new ApiRequestException($"Step {i + 1}: its API Request card is not on this pad any more.");
                    }
                }

                steps.Add(new PlannedStep
                {
                    Number = i + 1,
                    Name = step.Name.Length == 0 && request is not null ? Calendar.OutsideText.Clean(request.Title, 200) : RequestChainElementCore.NameOf(step),
                    Step = step,
                    Data = request is null ? step.Request! : ApiRequestElementCore.Load(request.TextContent).Data,
                    Secrets = request is null ? new StepSecrets(secrets, step.Id) : secrets,
                    SecretsOf = request?.Id ?? card.Id,
                    KeptBefore = new Dictionary<string, int>(kept, StringComparer.OrdinalIgnoreCase)
                });
                foreach (ChainKeep keep in step.Keep)
                {
                    kept[keep.Name] = i + 1;
                }
            }

            return await new ChainPlanner(card.Id, card.BoardId, variables).PlanAsync(data, steps, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ApiRequestException("The saved values of this chain could not be read.");
        }
    }

    /// <summary>True when the user of this computer has seen and allowed exactly this, or, for a chain that stays on this PC, has allowed the card.</summary>
    public Task<bool> IsAllowedAsync(ChainPlan plan, CancellationToken ct = default) => IsAllowedAsync(plan, approvals, ct);

    internal static async Task<bool> IsAllowedAsync(ChainPlan plan, CommandApprovals approvals, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        // Asked again now: the secrets can have got another server since the plan was made.
        return plan.Questions.All(q => q.Step.Guard.Check(q.Question.Server, q.Question.IsServerSecret, q.Question.SavedKeys, q.Question.Variables) is null)
            && (await approvals.HasAsync(plan.Mark, ct).ConfigureAwait(false) || (plan.IsHarmless && await approvals.HasAsync(LocalMark(plan), ct).ConfigureAwait(false)));
    }

    /// <summary>The user's yes to what was shown (<see cref="ChainPlan.Addresses"/>). Only a click on the card may call it.</summary>
    public async Task AllowAsync(ChainPlan plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach ((PlannedStep step, ApiServerQuestion question) in plan.Questions)
        {
            step.Guard.Allow(question);
        }

        await approvals.AddAsync(plan.Mark, ct).ConfigureAwait(false);
        if (plan.IsHarmless)
        {
            await approvals.AddAsync(LocalMark(plan), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Makes one run, which is started once. The plan can be used for many, also at the same time.</summary>
    /// <exception cref="ApiRequestException">One of its steps can't be sent, or needs a value of a step that is left out.</exception>
    public ChainRun NewRun(ChainPlan plan, ChainOptions? options = null) => new(plan, options ?? new ChainOptions(), http, approvals, Wait);

    public async Task<string?> DescribeAsync(CanvasItem card, CancellationToken ct = default)
    {
        try
        {
            return await PlanAsync(card, ct).ConfigureAwait(false) is { Problem: null } plan ? plan.Details : null;
        }
        catch (ApiRequestException)
        {
            return null; // no steps yet, or something is missing
        }
    }

    /// <summary>For a hook. A chain that the user did not run or allow exactly like this does not start, also when it stays on this PC. The event's text is not used.</summary>
    public async Task<CardRunResult> RunAsync(CanvasItem card, string? input, CancellationToken ct = default)
    {
        try
        {
            ChainPlan plan = await PlanAsync(card, ct).ConfigureAwait(false);
            if (!await approvals.HasAsync(plan.Mark, ct).ConfigureAwait(false))
            {
                return CardRunResult.Failed("It was changed or never allowed. Click Run on its card once.");
            }

            ChainOutcome outcome = await NewRun(plan).RunAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return outcome.IsSuccess ? CardRunResult.Ok(outcome.Text) : CardRunResult.Failed(outcome.Text);
        }
        catch (ApiRequestException ex)
        {
            return CardRunResult.Failed(ex.Message);
        }
    }

    private static string LocalMark(ChainPlan plan) => ChainPlanner.MarkOf([plan.CardId.ToString("N"), "this PC"]);
}
