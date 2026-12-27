using System.Net;
using System.Text;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;

namespace Maswadda.Application.RequestChains;

/// <summary>A step that is switched on, with the request it sends as it was when the run was planned.</summary>
internal sealed class PlannedStep
{
    /// <summary>Its number on the card, which counts the switched-off steps too.</summary>
    public required int Number { get; init; }

    public required string Name { get; init; }

    public required ChainStep Step { get; init; }

    public required ApiRequestData Data { get; init; }

    /// <summary>Where the saved secrets of the request are: those of its card, or those of this step.</summary>
    public required IApiSecretStore Secrets { get; init; }

    public required Guid SecretsOf { get; init; }

    /// <summary>What earlier steps keep, with the number of the step.</summary>
    public required IReadOnlyDictionary<string, int> KeptBefore { get; init; }

    /// <summary>Its server is known only when an earlier step has answered.</summary>
    public bool IsServerFromAnswer { get; init; }

    /// <summary>Why it can't be sent now, like a variable without a value. A run that leaves it out does not mind.</summary>
    public string? Problem { get; set; }

    public ApiSecretGuard Guard => new(Secrets, SecretsOf);
}

/// <summary>
/// Everything a run of a chain sends, taken together at one moment: the steps, the requests, the variables and the table. It holds
/// secrets, so it lives only for the runs it was made for. Make it with <see cref="Automation.RequestChainRunner.PlanAsync"/>.
/// </summary>
public sealed class ChainPlan
{
    internal ChainPlan()
    {
    }

    public required Guid CardId { get; init; }

    public required int RowCount { get; init; }

    /// <summary>
    /// Names all that leaves the PC: methods, addresses, headers, bodies, their order, the table, what is kept, and the card. Another
    /// chain has another mark, and a changed one is not allowed any more.
    /// </summary>
    public required string Mark { get; init; }

    /// <summary>Every request goes to this PC, and no address comes from an answer.</summary>
    public required bool IsLocal { get; init; }

    /// <summary>Why the whole chain can't run now, for the user; null when it can. A part of it may still run.</summary>
    public string? Problem => Steps.FirstOrDefault(s => s.Problem is not null)?.Problem;

    /// <summary>It stays on this PC and deletes nothing, so one yes for the card is enough for the user's own clicks.</summary>
    internal bool IsHarmless => IsLocal && !Deletes;

    /// <summary>The whole chain for a question, without any secret.</summary>
    public required string Details { get; init; }

    /// <summary>The methods, the addresses and the names of the secrets, for a question.</summary>
    public required string Addresses { get; init; }

    /// <summary>
    /// Names everything that decides how a run goes, also what <see cref="Mark"/> leaves out because it does not leave the PC: the
    /// checks, the tries and the pauses. Runs of two plans can be compared only when this is the same.
    /// </summary>
    public required string Content { get; init; }

    /// <summary>The servers of all steps, for a question. A secret name is not among the words.</summary>
    public required IReadOnlyList<string> ShownServers { get; init; }

    /// <summary>The names of the secrets that go along, for a question.</summary>
    public required IReadOnlyList<string> Sends { get; init; }

    /// <summary>The most requests of one run, redirects aside.</summary>
    public int MostRequests => Rows.Count * Steps.Sum(s => ChainRules.TriesOf(s.Step, s.Data.Method));

    public bool Deletes => Steps.Any(s => s.Data.Method == "DELETE");

    /// <summary>The server of a step is known only when an earlier one has answered.</summary>
    public bool HasServerFromAnswer => Steps.Any(s => s.IsServerFromAnswer);

    /// <summary>This PC, or a computer that <see cref="ShownServers"/> stands for.</summary>
    public bool IsKnown(Uri address) => IsThisComputer(address) || Servers.Any(s => new Uri(s).IdnHost.Equals(address.IdnHost, StringComparison.OrdinalIgnoreCase));

    internal IReadOnlyList<PlannedStep> Steps { get; init; } = [];

    internal IReadOnlyList<IReadOnlyDictionary<string, ChainValue>> Rows { get; init; } = [];

    internal IReadOnlyDictionary<string, ChainValue> Variables { get; init; } = new Dictionary<string, ChainValue>();

    /// <summary>The servers that the user sees before the run.</summary>
    internal IReadOnlySet<string> Servers { get; init; } = new HashSet<string>();

    /// <summary>Saved secrets that belong to another server, or that were never sent to this one.</summary>
    internal IReadOnlyList<(PlannedStep Step, ApiServerQuestion Question)> Questions { get; init; } = [];

    /// <summary>True only for localhost and the loopback addresses. Every other name can lead to another computer.</summary>
    public static bool IsThisComputer(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? IPAddress.TryParse(address.IdnHost, out IPAddress? ip) && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
            : address.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Makes a <see cref="ChainPlan"/>: checks every request before the first one goes out.</summary>
internal sealed class ChainPlanner(Guid cardId, Guid padId, IVariableResolver? resolver)
{
    /// <summary>More of a body is not shown in a question; the mark still covers all of it.</summary>
    private const int MaxShownBody = 2_000;

    private readonly Dictionary<string, ChainValue> _variables = new(StringComparer.OrdinalIgnoreCase);

    /// <exception cref="ApiRequestException">It can't run; the message says which step and why.</exception>
    public async Task<ChainPlan> PlanAsync(ChainData data, IReadOnlyList<PlannedStep> steps, CancellationToken ct)
    {
        if (steps.Count == 0)
        {
            throw new ApiRequestException(data.Steps.Count == 0 ? "Add a request first." : "Every step is switched off.");
        }

        ChainTable table = ChainTable.Read(data.Table);
        if (table.Problem() is { } wrong)
        {
            throw new ApiRequestException(wrong);
        }

        var rows = new List<IReadOnlyDictionary<string, ChainValue>>();
        foreach (IReadOnlyList<string> cells in table.Rows)
        {
            var row = new Dictionary<string, ChainValue>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < table.Names.Count; i++)
            {
                row[table.Names[i]] = await CellAsync(i < cells.Count ? cells[i] : string.Empty, ct).ConfigureAwait(false);
            }

            rows.Add(row);
        }

        if (rows.Count == 0)
        {
            rows.Add(new Dictionary<string, ChainValue>());
        }

        HashSet<string> servers = new(StringComparer.Ordinal);
        List<(PlannedStep, ApiServerQuestion)> questions = [];
        List<string> details = [];
        List<string> addresses = [];
        List<string> all = [];
        HashSet<string> shownServers = new(StringComparer.Ordinal);
        HashSet<string> allSends = new(StringComparer.Ordinal);
        bool isLocal = true;
        var none = new Dictionary<string, ChainValue>();
        for (int s = 0; s < steps.Count; s++)
        {
            PlannedStep step = steps[s];
            await LoadVariablesAsync(step, ct).ConfigureAwait(false);
            bool isFromAnswer = IsServerFromAnswer(step, rows);
            if (isFromAnswer)
            {
                step = new PlannedStep
                {
                    Number = step.Number, Name = step.Name, Step = step.Step, Data = step.Data, Secrets = step.Secrets, SecretsOf = step.SecretsOf, KeptBefore = step.KeptBefore, IsServerFromAnswer = true
                };
                steps = [.. steps.Select((other, i) => i == s ? step : other)];
                isLocal = false;
            }

            HashSet<string> stepServers = [];
            HashSet<string> owners = [];
            foreach (IReadOnlyDictionary<string, ChainValue> row in rows)
            {
                var filler = new ChainFiller(step, row, _variables, memory: null);
                (ApiCall? call, string? problem) = await CheckAsync(step, filler, isFromAnswer).ConfigureAwait(false);
                if (call is null)
                {
                    step.Problem ??= problem;
                    string? known = isFromAnswer ? null : await ApiRequestBuilder.ServerAsync(step.Data.Address, t => Task.FromResult(new VariableText(filler.ForShowing(t), [], false))).ConfigureAwait(false);
                    isLocal &= known is not null && ChainPlan.IsThisComputer(new Uri(known));
                    stepServers.UnionWith(known is null ? [] : [known]);
                }
                else if (!isFromAnswer)
                {
                    string server = ApiSecretGuard.ServerOf(call.Address);
                    isLocal &= ChainPlan.IsThisComputer(call.Address);
                    servers.Add(server);
                    bool isServerSecret = call.IsAddressSecret && await ApiRequestBuilder.ServerAsync(step.Data.Address, t => Task.FromResult(new VariableText(filler.ForShowing(t), [], false))).ConfigureAwait(false) != server;
                    stepServers.Add(isServerSecret ? "a server whose name is a secret" : server);
                    if (step.Guard.Check(server, isServerSecret, filler.UsedKeys, filler.UsedVariables) is { } question && !questions.Any(q => q.Item1.SecretsOf == step.SecretsOf && q.Item1.Number == step.Number && q.Item2.Server == server))
                    {
                        questions.Add((step, question));
                        owners.UnionWith(question.Owners);
                    }
                }
            }

            // With one row its values are shown; with more, their names.
            var show = new ChainFiller(step, rows.Count == 1 ? rows[0] : none, _variables, memory: null);
            string text = show.Show(step.Data);
            int bodyAt = text.IndexOf("\n\n", StringComparison.Ordinal);
            string first = text.Split('\n', 2)[0];
            // A server that can't be read from the address as it stands there: from the table, without "https://", or with letters that only look alike.
            List<string> hidden = [.. stepServers.Where(server => !first.Contains(server, StringComparison.OrdinalIgnoreCase))];
            string where = isFromAnswer ? "\n   Its server comes from an earlier answer. You are asked before it goes to a new one outside this PC."
                : hidden.Count > 0 ? "\n   at " + string.Join(", ", hidden) : string.Empty;
            string sends = SendsText(text);
            shownServers.UnionWith(stepServers);
            allSends.UnionWith(SendsOf(text));
            addresses.Add($"{step.Number}. {first}{where}{(sends.Length == 0 ? string.Empty : $"\n   sends {sends}")}{(owners.Count == 0 ? string.Empty : $"\n   its saved secret was for {string.Join(" and ", owners)} until now")}");
            details.Add($"{step.Number}. {step.Name}{where}\n{(bodyAt >= 0 && text.Length - bodyAt > MaxShownBody ? $"{text[..(bodyAt + MaxShownBody)]}… ({text.Length - bodyAt:N0} characters)" : text)}"
                + string.Concat(step.Step.Keep.Select(k => $"\nkeeps {{{{{k.Name}}}}} from {Place(k)}")));
            all.Add(string.Join('\n', text, step.SecretsOf, string.Join(' ', stepServers.Order(StringComparer.Ordinal)), string.Join('\n', step.Step.Keep.Select(k => $"{k.Name} {k.From} {k.Path}")),
                step.Step.AsksAgain, step.Data.AcceptLocalCertificate));
        }

        string shownTable = data.Table.Length == 0 ? string.Empty : $"Once for each of {table.Rows.Count} rows:\n{data.Table.Trim()}";
        // The same words in the table mean another request when a variable in them got another value.
        IEnumerable<string> cellsNow = rows.SelectMany(r => r.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Select(c => c.Value.IsSecret ? string.Join(' ', c.Value.Variables) : c.Value.Text));
        return new ChainPlan
        {
            CardId = cardId,
            RowCount = rows.Count,
            Steps = steps,
            Rows = rows,
            Variables = _variables,
            Servers = servers,
            Questions = questions,
            IsLocal = isLocal,
            Mark = MarkOf([cardId.ToString("N"), .. all, data.Table, .. cellsNow]),
            Content = MarkOf([cardId.ToString("N"), .. all, .. cellsNow, System.Text.Json.JsonSerializer.Serialize(data), .. steps.Select(s => System.Text.Json.JsonSerializer.Serialize(s.Data))]),
            ShownServers = [.. shownServers.Select(Visible)],
            Sends = [.. allSends.Select(Visible)],
            Addresses = Visible(string.Join('\n', rows.Count > 1 ? addresses.Append($"Once for each of {rows.Count} rows.") : addresses)),
            Details = Visible(string.Join("\n\n", shownTable.Length == 0 ? details : details.Append(shownTable)))
        };
    }

    private static string Visible(string text) => string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(CommandElementCore.Visible));

    /// <summary>One mark for these parts; no two different lists have the same.</summary>
    internal static string MarkOf(IReadOnlyList<string> parts) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { Chain = parts })));

    internal static string Place(ChainKeep keep) => keep.From switch
    {
        ChainSource.Status => "the status",
        ChainSource.Header => $"the header {keep.Path}",
        _ => ChainRules.ShortPath(keep.Path)
    };

    /// <summary>What a shown request holds that is not shown: the names, and whether a saved secret is among it.</summary>
    internal static string SendsText(string shown) => string.Join(", ", SendsOf(shown));

    private static IEnumerable<string> SendsOf(string shown) =>
        VariableSyntax.Names(shown).Select(n => "{{" + n + "}}").Concat(shown.Contains(ChainMemory.Hidden, StringComparison.Ordinal) ? ["a saved secret"] : []);

    private static async Task<(ApiCall? Call, string? Problem)> CheckAsync(PlannedStep step, ChainFiller filler, bool isFromAnswer)
    {
        try
        {
            if (filler.ForSending(step.Step.Value) is { Missing: { Count: > 0 } missing })
            {
                throw new ApiRequestException($"No value for: {string.Join(", ", missing)}.");
            }

            if (filler.ForSending(step.Data.Address).Text.Any(char.IsControl))
            {
                throw new ApiRequestException("The address has a line break or another control character.");
            }

            return (await filler.BuildAsync(isFromAnswer ? step.Data with { Address = "http://localhost/" } : step.Data).ConfigureAwait(false), null);
        }
        catch (ApiRequestException ex)
        {
            return (null, $"Step {step.Number}: {ex.Message}");
        }
    }

    /// <summary>True when a kept value stands where the server is written.</summary>
    private bool IsServerFromAnswer(PlannedStep step, IReadOnlyList<IReadOnlyDictionary<string, ChainValue>> rows) => rows.Any(row =>
    {
        string address = VariableSyntax.Replace(step.Data.Address.Trim(), name => step.KeptBefore.ContainsKey(name) ? null : (row.GetValueOrDefault(name) ?? _variables.GetValueOrDefault(name))?.Text);
        int start = address.IndexOf("://", StringComparison.Ordinal) is var at and >= 0 ? at + 3 : 0;
        int end = address.IndexOfAny(['/', '?', '#', '\\'], start) is var slash and >= 0 ? slash : address.Length;
        return VariableSyntax.Names(address[..end]).Any(step.KeptBefore.ContainsKey);
    });

    private async Task<ChainValue> CellAsync(string cell, CancellationToken ct)
    {
        await LoadAsync(cell, ct).ConfigureAwait(false);
        List<ChainValue> used = [];
        string text = VariableSyntax.Replace(cell.Trim(), name =>
        {
            if (!_variables.TryGetValue(name, out ChainValue? value))
            {
                throw new ApiRequestException($"No value for {{{{{name}}}}} in the table.");
            }

            used.Add(value);
            return value.Text;
        });
        return new ChainValue(text, used.Any(v => v.IsSecret), variables: [.. used.SelectMany(v => v.Variables)]);
    }

    private async Task LoadVariablesAsync(PlannedStep step, CancellationToken ct)
    {
        IEnumerable<string?> texts = step.Data.Query.Concat(step.Data.Headers).Concat(step.Data.Form).Select(r => r.Secret ? step.Secrets.Get(step.SecretsOf, ApiRequestRules.RowKey(r.Id)) : r.Value)
            .Concat([step.Data.Address, step.Data.Body, step.Data.User, step.Step.Value])
            .Concat(new[] { ApiRequestRules.TokenKey, ApiRequestRules.PasswordKey, ApiRequestRules.ApiKeyKey }.Select(k => step.Secrets.Get(step.SecretsOf, k)));
        foreach (string? text in texts)
        {
            await LoadAsync(text, ct).ConfigureAwait(false);
        }
    }

    /// <summary>One look at each variable, so that the run sends what the question showed.</summary>
    private async Task LoadAsync(string? text, CancellationToken ct)
    {
        foreach (string name in VariableSyntax.Names(text).Where(n => !_variables.ContainsKey(n)))
        {
            if (resolver is not null && await resolver.ResolveAsync("{{" + name + "}}", padId, withSecrets: true, ct).ConfigureAwait(false) is { Missing.Count: 0 } value)
            {
                _variables[name] = new ChainValue(value.Text, value.HasSecret, variables: value.HasSecret ? [name] : []);
            }
        }
    }
}
