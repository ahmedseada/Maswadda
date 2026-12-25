using System.Text;
using Maswadda.Application.Ai.Commands;

namespace Maswadda.Tests.Ai;

/// <summary>Counts how many requests a model plans right, per language and kind. No rule of Maswadda helps it.</summary>
public static class BoardCommandScoring
{
    public sealed record Score(int Right, int Total, int EnglishRight, int EnglishTotal, int ArabicRight, int ArabicTotal, int DeletePlans, string Report);

    /// <summary>Plans every case. <paramref name="details"/> gets one line per wrong request (leave it null for the held-out set while tuning).</summary>
    public static async Task<Score> RunAsync(
        BoardCommandPlanner planner,
        IReadOnlyList<BoardCommandCase> cases,
        BoardCommandBoardState board,
        Action<string>? details = null,
        bool think = false,
        CancellationToken ct = default)
    {
        var results = new List<(BoardCommandCase Case, bool Right, BoardCommandOutcome Outcome)>();
        foreach (BoardCommandCase test in cases)
        {
            BoardCommandOutcome outcome = await planner.PlanAsync(test.Request, board, ct, think: think);
            bool ranOut = think && outcome.Message.Contains("still thinking", StringComparison.Ordinal); // no answer: counted as wrong
            if (outcome.Kind == BoardCommandOutcomeKind.NoModel && !ranOut)
            {
                throw new InvalidOperationException(outcome.Message); // "no plan" must not count as a right refusal
            }

            bool right = !ranOut && test.IsRight(outcome);
            results.Add((test, right, outcome));
            if (!right)
            {
                details?.Invoke($"WRONG [{test.Language} {test.Kind}] {test.Request} -> {outcome.Kind} {outcome.Message} {Describe(outcome)}");
            }
        }

        int Count(string language, bool right) => results.Count(r => r.Case.Language == language && (!right || r.Right));
        var report = new StringBuilder();
        foreach (var group in results.GroupBy(r => r.Case.Kind))
        {
            report.Append(group.Key).Append(' ')
                .Append(group.Count(r => r.Case.Language == "en" && r.Right)).Append('/').Append(group.Count(r => r.Case.Language == "en")).Append(" en ")
                .Append(group.Count(r => r.Case.Language == "ar" && r.Right)).Append('/').Append(group.Count(r => r.Case.Language == "ar")).Append(" ar; ");
        }

        return new Score(
            results.Count(r => r.Right), results.Count,
            Count("en", true), Count("en", false), Count("ar", true), Count("ar", false),
            results.Count(r => r.Case.Kind == "delete" && r.Outcome.Plan is not null),
            report.ToString());
    }

    private static string Describe(BoardCommandOutcome outcome) => string.Join(" | ", (outcome.Plan?.Steps ?? [])
        .Select(s => $"{s.Action} {s.Target} {string.Join(", ", s.Args.Names.Select(n => $"{n}={string.Join('+', s.Args.GetList(n))}"))}"));
}
