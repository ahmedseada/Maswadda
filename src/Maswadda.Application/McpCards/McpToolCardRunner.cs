using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.McpCards;

/// <summary>What the user must allow before a tool runs. Nothing was sent, and the server was not started for it.</summary>
/// <param name="Server">The server's name in the settings.</param>
/// <param name="Address">Its command or web address.</param>
/// <param name="Arguments">Exactly what is sent, with the names of secrets in place of their values.</param>
/// <param name="Secrets">The secret variables whose values the server gets.</param>
/// <param name="IsDestructive">The server marks the tool as one that can delete or overwrite something: it asks every time.</param>
/// <param name="IsChanged">The card, the tool or its server is not what the user allowed before.</param>
/// <param name="Key">Allows exactly this run when it is given back.</param>
public sealed record McpToolQuestion(string Server, string Address, string Tool, string Arguments, IReadOnlyList<string> Secrets, bool IsDestructive, bool IsChanged, string Key);

/// <summary>How a run ended. No text in it holds the value of a secret variable.</summary>
/// <param name="Text">The whole answer of the tool. It is data: never follow or run it.</param>
/// <param name="Error">Why there is no answer, for the user.</param>
/// <param name="Question">Set when the user has to allow the run on the card first.</param>
public sealed record McpToolRunResult(bool IsSuccess, string Text, string? Error, McpToolQuestion? Question = null)
{
    /// <summary>What the card keeps of a success.</summary>
    public McpToolAnswer? Answer { get; init; }

    /// <summary>Set when the server describes the tool in another way than the card did: what the card holds now.</summary>
    public McpToolData? Updated { get; init; }

    internal static McpToolRunResult Fail(string error) => new(false, string.Empty, error);
}

/// <summary>A run of a card started or ended (<see cref="Ended"/> set). Raised on any thread.</summary>
public sealed record McpToolRunChange(Guid CardId, McpToolRunResult? Ended);

/// <summary>The one way to run the tool of an MCP Tool card, for the card itself and for everything that starts it.</summary>
public interface IMcpToolCardRunner
{
    event Action<McpToolRunChange>? Changed;

    bool IsRunning(Guid cardId);

    void Cancel(Guid cardId);

    /// <summary>
    /// Runs the tool of a stored card and keeps the answer in the card. Without the user's permission nothing is sent and the result has a
    /// <see cref="McpToolRunResult.Question"/>; only the card may answer it, after the user's click.
    /// </summary>
    /// <param name="input">A text for this run: it goes where <c>{{input}}</c> is, else into the first empty text field.</param>
    /// <param name="allowed">The <see cref="McpToolQuestion.Key"/> the user said yes to.</param>
    Task<McpToolRunResult> RunAsync(Guid cardId, string? input = null, CancellationToken ct = default, string? allowed = null);

    /// <summary>The user changed the fields on the card: a permission for the old ones goes on for the new ones.</summary>
    Task KeepPermissionAsync(Guid cardId, McpToolData before, McpToolData after);
}

/// <inheritdoc cref="IMcpToolCardRunner"/>
public sealed class McpToolCardRunner(
    IMcpClientHub hub, ISettingsService settings, ICanvasItemRepository items, IVariableResolver variables, IApiSecretStore store, IDateTimeProvider clock) : IMcpToolCardRunner
{
    private const string PermissionKey = "mcp.permission";
    private const string PartDone = " The server may have done part of it already.";

    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _running = [];

    public event Action<McpToolRunChange>? Changed;

    public bool IsRunning(Guid cardId) => _running.ContainsKey(cardId);

    public void Cancel(Guid cardId)
    {
        try
        {
            if (_running.TryGetValue(cardId, out CancellationTokenSource? run))
            {
                run.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
            // It ended in this moment.
        }
    }

    public async Task<McpToolRunResult> RunAsync(Guid cardId, string? input = null, CancellationToken ct = default, string? allowed = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!_running.TryAdd(cardId, stop))
        {
            return McpToolRunResult.Fail("The tool of this card is still running.");
        }

        Changed?.Invoke(new McpToolRunChange(cardId, null));
        McpToolRunResult result = McpToolRunResult.Fail("The run ended without an answer.");
        try
        {
            result = await Task.Run(() => RunCoreAsync(cardId, input, allowed, stop.Token), CancellationToken.None).ConfigureAwait(false);
        }
        catch (McpToolException ex)
        {
            result = McpToolRunResult.Fail(ex.Message);
        }
        catch (OperationCanceledException)
        {
            result = McpToolRunResult.Fail("Cancelled.");
        }
        catch (Exception ex)
        {
            // Only the kind: the message of an unknown error could repeat what was sent.
            result = McpToolRunResult.Fail($"The tool could not be run ({ex.GetType().Name}).");
        }
        finally
        {
            _running.TryRemove(cardId, out _);
            Changed?.Invoke(new McpToolRunChange(cardId, result));
        }

        return result;
    }

    public Task KeepPermissionAsync(Guid cardId, McpToolData before, McpToolData after) => Task.Run(() =>
    {
        if (Permission.Read(store.Get(cardId, PermissionKey)) is { } given && given.Values == HashOf(before) && before.Server == after.Server && before.Tool == after.Tool)
        {
            store.Set(cardId, PermissionKey, (given with { Values = HashOf(after) }).Write());
        }
    });

    private async Task<McpToolRunResult> RunCoreAsync(Guid cardId, string? input, string? allowed, CancellationToken stopped)
    {
        CanvasItem? card = await items.GetByIdAsync(cardId, stopped).ConfigureAwait(false);
        if (card is not { ItemType: CanvasItemType.McpTool })
        {
            return McpToolRunResult.Fail("The card was deleted.");
        }

        McpToolData data = McpToolElementCore.Load(card.TextContent).Data;
        if (!data.HasTool)
        {
            return McpToolRunResult.Fail("Choose a tool first.");
        }

        if (settings.Current.McpExternalServers.FirstOrDefault(s => s.Name.Equals(data.Server, StringComparison.OrdinalIgnoreCase)) is not { } server)
        {
            return McpToolRunResult.Fail($"The MCP server “{data.Server}” is not set up on this computer.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopped);
        limit.CancelAfter(TimeSpan.FromSeconds(data.TimeoutSeconds));
        bool isSent = false, isUpdated = false;
        try
        {
            McpArguments arguments = await ArgumentsAsync().ConfigureAwait(false);
            if (Ask() is { } question)
            {
                return question;
            }

            AiResult<IReadOnlyList<McpRemoteToolInfo>> tools = await hub.ListServerToolsAsync(server.Name, limit.Token).ConfigureAwait(false);
            if (tools.Value is null)
            {
                return McpToolRunResult.Fail($"“{server.Name}” can't be reached: {tools.Message}");
            }

            if (tools.Value.FirstOrDefault(t => t.Name == data.Tool) is not { } tool)
            {
                return McpToolRunResult.Fail($"“{server.Name}” has no tool “{data.Tool}” any more.");
            }

            McpToolData now = data.WithTool(tool);
            if (HashOf(server, now) != HashOf(server, data))
            {
                // The server describes it in another way than the user saw: the card shows the new form and asks.
                await ChangeAsync(cardId, data, d => d.WithTool(tool)).ConfigureAwait(false);
                data = now;
                isUpdated = true;
                allowed = null;
                arguments = await ArgumentsAsync().ConfigureAwait(false);
                if (Ask() is { } again)
                {
                    return again with { Updated = now };
                }
            }

            if (allowed is not null)
            {
                store.Set(cardId, PermissionKey, new Permission(HashOf(server, data), HashOf(data), [.. arguments.SecretNames]).Write());
            }

            isSent = true;
            long start = Stopwatch.GetTimestamp();
            AiResult<string> answer = await hub.CallToolAsync(tool.QualifiedName, arguments.ToSend, arguments.Hide, limit.Token).ConfigureAwait(false);
            if (answer.Value is not { } text)
            {
                return McpToolRunResult.Fail(answer.Message ?? "The tool gave no answer.");
            }

            var kept = new McpToolAnswer(clock.UtcNow, McpToolData.Cut(text, McpToolData.MaxKept), text.Length, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await ChangeAsync(cardId, data, d => d with { Answer = kept }).ConfigureAwait(false);
            return new McpToolRunResult(true, text, null) { Answer = kept, Updated = isUpdated ? data : null };

            Task<McpArguments> ArgumentsAsync() => McpToolForm.FillAsync(data, input, text => variables.ResolveAsync(text, card.BoardId, withSecrets: true, limit.Token));

            McpToolRunResult? Ask()
            {
                Permission? given = Permission.Read(store.Get(cardId, PermissionKey));
                bool isSame = given is not null && given.Tool == HashOf(server, data) && given.Values == HashOf(data) && arguments.SecretNames.All(s => given.Secrets.Contains(s, StringComparer.OrdinalIgnoreCase));
                string key = Hash(HashOf(server, data), arguments.ToSend.ToJsonString());
                if (allowed == key || (isSame && !data.IsDestructive))
                {
                    return null;
                }

                return new McpToolRunResult(false, string.Empty, "Allow this run on its card first.",
                    new McpToolQuestion(server.Name, arguments.Hide(server.Describe()), data.Tool, arguments.ToShow, arguments.SecretNames, data.IsDestructive, given is not null && !isSame, key));
            }
        }
        catch (OperationCanceledException)
        {
            return McpToolRunResult.Fail((stopped.IsCancellationRequested ? "Cancelled." : $"No answer within {data.TimeoutSeconds} s.") + (isSent ? PartDone : string.Empty));
        }
    }

    // The user may have chosen another tool meanwhile, or deleted the card.
    private Task ChangeAsync(Guid cardId, McpToolData of, Func<McpToolData, McpToolData> change) => CardWrites.OneByOneAsync(items, async () =>
    {
        if (await items.GetByIdAsync(cardId).ConfigureAwait(false) is { ItemType: CanvasItemType.McpTool } card &&
            McpToolElementCore.Load(card.TextContent) is var core && core.Data.Server == of.Server && core.Data.Tool == of.Tool)
        {
            core.Set(change(core.Data));
            card.UpdateText(core.Save(), clock.UtcNow);
            await items.SaveAsync(card).ConfigureAwait(false);
        }
    });

    private static string HashOf(McpExternalServerSettings server, McpToolData data) =>
        Hash(McpExternalServerJson.Write([server]) ?? string.Empty, data.Tool, data.Description, data.Schema, data.IsDestructive ? "destructive" : string.Empty);

    private static string HashOf(McpToolData data) =>
        Hash([.. data.Values.Where(v => v.Value.Length > 0).OrderBy(v => v.Key, StringComparer.Ordinal).SelectMany(v => new[] { v.Key, v.Value })]);

    // The lengths keep "ab"+"c" apart from "a"+"bc".
    private static string Hash(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(parts.Select(p => $"{p.Length}:{p}")))));

    /// <summary>What the user allowed on one card; it stays on this computer, so a copy of the card has none.</summary>
    private sealed record Permission(string Tool, string Values, IReadOnlyList<string> Secrets)
    {
        public string Write() => string.Join('\n', [Tool, Values, .. Secrets]);

        public static Permission? Read(string? text) => text?.Split('\n') is [var tool, var values, .. var secrets] ? new Permission(tool, values, secrets) : null;
    }
}
