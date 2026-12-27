using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Repositories;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Automation;

/// <summary>What the Event cards see in repositories, and the issues that hooks create there.</summary>
public sealed partial class AutomationEngine
{
    /// <summary>More than this at once, as after a night offline, is this many events and one that counts the rest.</summary>
    public const int MaxAtOnce = 3;

    private const int MaxMade = 20;
    private const int MaxNamedRows = 30;

    private readonly Dictionary<string, DateTimeOffset> _looked = [];

    private void Looked(string key, RepositoryAddress repository, EventKind kind, RepositoryPage page)
    {
        lock (_gate)
        {
            if (!_watches.ContainsKey(key))
            {
                return;
            }

            _looked[key] = _parts.Clock.UtcNow;
        }

        Post(() =>
        {
            TakeLook(key, repository, kind, page);
            return Task.CompletedTask;
        });
    }

    private void TakeLook(string key, RepositoryAddress repository, EventKind kind, RepositoryPage page)
    {
        Dictionary<string, MadeIssue> made = kind == EventKind.NewIssue ? MadeOn(repository, page) : [];
        foreach (Armed armed in Matching(a => a.Key == key))
        {
            IReadOnlyList<RepositoryItem> added = [];
            _parts.Switches.Change(armed.CardId, kept =>
            {
                if (kept is not { IsOn: true })
                {
                    return kept;
                }

                (RepositoryMemory next, added) = RepositoryMemory.Compare(kept.Memory, key, kind, page);
                return ReferenceEquals(next, kept.Memory) ? kept : kept with { Memory = next };
            });

            // An issue that this card led to is no news for it.
            List<RepositoryItem> news = [.. added.Where(i => !made.TryGetValue(i.Id, out MadeIssue? own) || (own.EventCardId != armed.CardId && !armed.Hooks.Any(own.Chain.Contains)))];
            List<RepositoryItem> rest = [.. news.Skip(MaxAtOnce)];
            foreach (RepositoryItem item in news.Take(MaxAtOnce).Reverse())
            {
                Deliver(armed, TitleOf(repository, kind, item), TextOf(item), ChainOf([item]));
            }

            if (rest.Count > 0)
            {
                string count = page.Next is not null && added.Count == page.Items.Count ? $"At least {rest.Count}" : $"{rest.Count}";
                string rows = string.Join('\n', rest.Take(MaxNamedRows).Select(i => $"{i.Number} {i.Title}\n{i.WebAddress}"));
                Deliver(armed, $"{count} more in {repository.Label}: {ManyWords(repository.Words, kind, rest.Count)}", OutsideText.Clean(rows, EventOccurrence.MaxText, keepLines: true), ChainOf(rest));
            }

            Changed?.Invoke(armed.CardId);
        }

        IReadOnlyList<Guid> ChainOf(IEnumerable<RepositoryItem> items) => [.. items.SelectMany(i => made.TryGetValue(i.Id, out MadeIssue? own) ? own.Chain : []).Distinct()];
    }

    private static string TitleOf(RepositoryAddress repository, EventKind kind, RepositoryItem item)
    {
        string what = kind switch
        {
            EventKind.BuildFailed => $"{RepositoryWords.Start(repository.Words.Build)} failed",
            EventKind.ReviewRequested => "Your review is requested",
            _ => $"New {repository.Words.Issue}"
        };
        return $"{what} in {OutsideText.Clean(repository.Label, 70)}: {OutsideText.Clean(item.Title, 80)} ({item.Number})";
    }

    private static string ManyWords(RepositoryWords words, EventKind kind, int count)
    {
        string s = count == 1 ? string.Empty : "s";
        return kind switch
        {
            EventKind.BuildFailed => $"failed {words.Build}{s}",
            EventKind.ReviewRequested => $"review{s} requested",
            _ => $"new {words.Issue}{s}"
        };
    }

    /// <summary>What a hook works with. The address is made from the repository's names, not taken from the answer.</summary>
    private static string TextOf(RepositoryItem item) => OutsideText.Clean(
        string.Join('\n', new[]
        {
            item.Title,
            string.Join(" · ", new[] { $"{item.Kind} {item.Number}", item.State, item.Author }.Where(p => p.Length > 0)),
            string.Join(", ", item.Labels),
            item.WebAddress
        }.Where(l => l.Length > 0)),
        EventOccurrence.MaxText, keepLines: true);

    // ---------------------------------------------------------------- issues that hooks create

    private async Task<HookOutcome> CreateIssueAsync(HookAt hook, HookLinks links, EventOccurrence occurrence, IReadOnlyList<Guid> chain, CancellationToken ct)
    {
        CanvasItem target = links.Target!;
        string name = $"“{OutsideText.Clean(target.Title, 60)}”";
        if (_parts.Changes is not { } changes || _parts.Window is not { } window)
        {
            return HookOutcome.Failed("Repositories can't be changed here");
        }

        // The user's line and card choose the repository; the text of the event never does.
        if (RepositoryElementCore.Load(target.TextContent).Repository is not { } repository)
        {
            return HookOutcome.Failed($"{name} has no repository yet");
        }

        if (await window.ChangesOfAsync(hook.Card.BoardId, target.Id).ConfigureAwait(false) is not { } control)
        {
            return HookOutcome.Failed($"No issue was created: open this pad and allow changes in the right-click menu of {name}");
        }

        var action = new RepositoryAction(RepositoryActionKind.CreateIssue)
        {
            Title = OutsideText.Clean(occurrence.Title, RepositoryAction.MaxTitle),
            Text = OutsideText.Clean(occurrence.Text, RepositoryAction.MaxText, keepLines: true)
        };
        var made = new MadeIssue(Guid.NewGuid(), repository.WebAddress, action.Title, null, occurrence.EventCardId, chain);
        RepositoryResult<RepositoryDone>? result = null;
        try
        {
            result = await changes.RunAsync(control, repository, action, async (plan, token) =>
            {
                bool isAgreed = await AskOnceAsync(hook, links, plan, token).ConfigureAwait(false);
                if (isAgreed)
                {
                    // Before it is sent: a look can see the new issue sooner than its answer comes.
                    ChangeMade(hook.Id, all => [made, .. all.Take(MaxMade - 1)]);
                }

                return isAgreed;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            // Without an answer it may exist, and is then known by its title.
            ChangeMade(hook.Id, all => result?.Value is { } done ? [.. all.Select(m => m.Id == made.Id ? m with { Number = NumberIn(done.WebAddress) ?? m.Number } : m)]
                : result?.Problem == RepositoryProblem.Unsure ? all
                : [.. all.Where(m => m.Id != made.Id)]);
        }

        return result.Value is { } end ? HookOutcome.Done(end.Message)
            : result.Problem == RepositoryProblem.None ? HookOutcome.Skipped("You said no, so nothing was created")
            : HookOutcome.Failed(result.Message);
    }

    /// <summary>Shows the question of <see cref="RepositoryControl"/> on the hook's card, or in its "When…" and waits for the user's answer.</summary>
    private async Task<bool> AskOnceAsync(HookAt hook, HookLinks links, RepositoryPlan plan, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var question = new HookQuestion(plan.Title, plan.Message, Guid.NewGuid().ToString("N"), links.LineId!.Value, links.Target!.Id) { ConfirmLabel = plan.ConfirmLabel, Once = answer };
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            _questions[hook.Id] = (question, null);
        }

        Note(hook.Id, HappenedKind.Asked, $"Waits for your yes: {plan.Title}");
        _parts.Window!.Notify(hook.Card.Title, $"{plan.Title} {(hook.OnCard is null ? "Answer on the Hook card." : "Answer under “When…” on this card.")}", hook.Card.BoardId, hook.Card.Id);
        try
        {
            return await answer.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (_questions.TryGetValue(hook.Id, out var asked) && ReferenceEquals(asked.Question, question))
                {
                    _questions.Remove(hook.Id);
                }
            }

            Changed?.Invoke(hook.Id);
        }
    }

    private void ChangeMade(Guid hookId, Func<IReadOnlyList<MadeIssue>, IReadOnlyList<MadeIssue>> change) =>
        _parts.Switches.Change(hookId, kept => kept is null ? null : kept with { Made = change(kept.Made) });

    /// <summary>The rows of a page that hooks of this computer created, by id.</summary>
    private Dictionary<string, MadeIssue> MadeOn(RepositoryAddress repository, RepositoryPage page)
    {
        Dictionary<string, MadeIssue> found = [];
        foreach (CardSwitch hook in _parts.Switches.All().Where(s => s.Made.Count > 0))
        {
            foreach (MadeIssue made in hook.Made.Where(m => string.Equals(m.Repository, repository.WebAddress, StringComparison.OrdinalIgnoreCase)))
            {
                RepositoryItem? row = made.Number is { } number
                    ? page.Items.FirstOrDefault(i => RepositoryMemory.IdOf(i) == number)
                    : page.Items.FirstOrDefault(i => i.Title == made.Title && !hook.Made.Any(m => m.Number is { } other && other == RepositoryMemory.IdOf(i)));
                if (row is null || !found.TryAdd(row.Id, made) || made.Number is not null)
                {
                    continue;
                }

                ChangeMade(hook.CardId, all => [.. all.Select(m => m.Id == made.Id ? m with { Number = RepositoryMemory.IdOf(row) } : m)]);
            }
        }

        return found;
    }

    /// <summary>The number at the end of the page of a new issue; null for any other page.</summary>
    private static long? NumberIn(string webAddress) =>
        long.TryParse(webAddress[(webAddress.LastIndexOf('/') + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long number) ? number : null;
}
