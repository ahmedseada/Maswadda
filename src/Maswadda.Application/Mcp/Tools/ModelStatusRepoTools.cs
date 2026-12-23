using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp.Tools;

/// <summary>What the model tool does.</summary>
public enum McpModelMode
{
    Generate,
    Chat,
    Summarize,
    Rewrite,
    Embed
}

/// <summary>One chat message.</summary>
public sealed class McpChatMessage
{
    [Description("system, user or assistant.")]
    [RegularExpression("^(system|user|assistant)$")]
    public required string Role { get; init; }

    [Description("The message text.")]
    public required string Content { get; init; }
}

/// <summary>
/// maswadda_model: Maswadda's already-loaded local models (tiny by default, per the model tier in Settings) for
/// generate, chat, summarize, rewrite and embed, through the existing text-assistant, conversation and embedding ports.
/// </summary>
public sealed class ModelTool(
    McpToolServices services,
    IAiTextAssistant? assistant = null,
    ISpatialConversationPort? conversation = null,
    ITextEmbeddingPort? embeddings = null) : McpTool<ModelTool.Args>(services)
{
    public override string Name => "maswadda_model";

    public override string Description =>
        "Use Maswadda's local language models (shared with the app, so nothing is loaded twice): mode generate " +
        "(prompt), chat (messages, optional think), summarize (texts or prompt), rewrite (prompt + instruction) or " +
        "embed (texts → vectors). Models follow the model tier chosen in Maswadda (tiny by default).";

    protected override TimeSpan Timeout => TimeSpan.FromMinutes(5);

    protected override string? Validate(Args args) => args.Mode switch
    {
        McpModelMode.Generate when string.IsNullOrWhiteSpace(args.Prompt) => "generate needs 'prompt'.",
        McpModelMode.Chat when args.Messages is not { Count: > 0 } || args.Messages[^1].Role != "user" => "chat needs 'messages' ending with a user message.",
        McpModelMode.Summarize when args.Texts is not { Count: > 0 } && string.IsNullOrWhiteSpace(args.Prompt) => "summarize needs 'texts' or 'prompt'.",
        McpModelMode.Rewrite when string.IsNullOrWhiteSpace(args.Prompt) || string.IsNullOrWhiteSpace(args.Instruction) => "rewrite needs 'prompt' and 'instruction'.",
        McpModelMode.Embed when args.Texts is not { Count: > 0 } => "embed needs 'texts'.",
        _ => null
    };

    protected override async Task<object?> ExecuteAsync(Args args, McpCallContext context, CancellationToken ct)
    {
        switch (args.Mode)
        {
            case McpModelMode.Generate:
            {
                BranchedReplyResult reply = (await Conversation().GenerateBranchedReplyAsync([], args.Prompt!, args.Think, ct).ConfigureAwait(false))
                    .ValueOrThrow("Generation");
                return new { text = reply.Answer, reasoning = reply.ReasoningTrace, tokens_per_second = Math.Round(reply.TokensPerSecond, 1) };
            }

            case McpModelMode.Chat:
            {
                List<McpChatMessage> messages = [.. args.Messages!];
                IReadOnlyList<ConversationTurnInput> history = [.. messages.Take(messages.Count - 1).Select(m => new ConversationTurnInput(m.Role, m.Content))];
                BranchedReplyResult reply = (await Conversation().GenerateBranchedReplyAsync(history, messages[^1].Content, args.Think, ct).ConfigureAwait(false))
                    .ValueOrThrow("Chat");
                return new { message = new { role = "assistant", content = reply.Answer }, reasoning = reply.ReasoningTrace };
            }

            case McpModelMode.Summarize:
            {
                IReadOnlyList<string> texts = args.Texts is { Count: > 0 } list ? list : [args.Prompt!];
                return new { text = (await Assistant().SummarizeAsync(texts, ct).ConfigureAwait(false)).ValueOrThrow("Summarize") };
            }

            case McpModelMode.Rewrite:
                return new { text = (await Assistant().RewriteAsync(args.Prompt!, args.Instruction!, ct).ConfigureAwait(false)).ValueOrThrow("Rewrite") };

            default:
            {
                ITextEmbeddingPort port = embeddings ?? throw McpToolException.Unavailable("No embedding model is wired in this build.");
                IReadOnlyList<float[]> vectors = (await port.EmbedAsync(args.Texts!, ct).ConfigureAwait(false)).ValueOrThrow("Embed");
                return new { embeddings = vectors, dimensions = vectors.Count == 0 ? 0 : vectors[0].Length };
            }
        }
    }

    private ISpatialConversationPort Conversation() =>
        conversation ?? throw McpToolException.Unavailable("Local chat models are not available in this build.");

    private IAiTextAssistant Assistant() =>
        assistant ?? throw McpToolException.Unavailable("Local text models are not available in this build.");

    public sealed class Args
    {
        [Description("generate, chat, summarize, rewrite or embed.")]
        public required McpModelMode Mode { get; init; }

        [Description("Prompt (generate), text to summarize or rewrite.")]
        [StringLength(100_000)]
        public string? Prompt { get; init; }

        [Description("Conversation for chat, ending with the user's message.")]
        [MaxLength(64)]
        public IReadOnlyList<McpChatMessage>? Messages { get; init; }

        [Description("Texts to summarize together, or to embed.")]
        [MaxLength(256)]
        public IReadOnlyList<string>? Texts { get; init; }

        [Description("How to rewrite (rewrite mode), e.g. 'formal Arabic' or 'three bullet points'.")]
        [StringLength(500)]
        public string? Instruction { get; init; }

        [Description("Let a reasoning model think before answering (generate and chat).")]
        public bool Think { get; init; }
    }
}

/// <summary>maswadda_status: read-only diagnostics of the server, its tools, sessions, refusals and the client hub.</summary>
public sealed class StatusTool(
    McpToolServices services,
    McpActivityMonitor monitor,
    Func<McpToolCatalog> catalog,
    IMcpClientHub? hub = null) : McpTool<McpNoArguments>(services)
{
    public override string Name => "maswadda_status";

    public override string Description =>
        "Read-only diagnostics of Maswadda's MCP server: endpoint, tools with access and per-tool calls, failures, " +
        "p50/p99 latency, sessions, refusals (wrong token, too many sessions), and the external servers of the client hub.";

    protected override Task<object?> ExecuteAsync(McpNoArguments args, McpCallContext context, CancellationToken ct)
    {
        McpServerStatus server = monitor.ServerStatus;
        McpActivitySnapshot activity = monitor.Snapshot();
        Dictionary<string, McpToolStats> stats = activity.Tools.ToDictionary(t => t.Tool, StringComparer.Ordinal);
        object result = new
        {
            server = new
            {
                running = server.IsRunning,
                endpoint = server.HttpEndpoint,
                stdio_pipe = server.PipeName,
                tools = server.ToolCount,
                started_at = server.StartedAt,
                error = server.Error,
                sessions_active = activity.ActiveSessions,
                sessions_total = activity.TotalSessions,
                requests = activity.Requests,
                request_errors = activity.RequestErrors,
                request_p50_ms = activity.RequestP50Ms,
                request_p99_ms = activity.RequestP99Ms,
                bytes_in = activity.BytesIn,
                bytes_out = activity.BytesOut,
                recent_clients = activity.RecentClients,
                refusals = activity.Refusals
            },
            tools = catalog().Tools.Select(t => new
            {
                name = t.Name,
                access = t.Access.ToString().ToLowerInvariant(),
                calls = stats.GetValueOrDefault(t.Name)?.Calls ?? 0,
                failures = stats.GetValueOrDefault(t.Name)?.Failures ?? 0,
                denied = stats.GetValueOrDefault(t.Name)?.Denied ?? 0,
                p50_ms = stats.GetValueOrDefault(t.Name)?.P50Ms ?? 0,
                p99_ms = stats.GetValueOrDefault(t.Name)?.P99Ms ?? 0,
                last_error = stats.GetValueOrDefault(t.Name)?.LastError
            }).ToList(),
            external_servers = (hub?.Servers ?? []).Select(s => new
            {
                name = s.Settings.Name,
                transport = s.Settings.Transport.ToString().ToLowerInvariant(),
                health = s.Health.ToString().ToLowerInvariant(),
                tools = s.ToolCount,
                latency_ms = s.LastLatencyMs,
                errors = s.Errors,
                last_error = s.LastError
            }).ToList()
        };
        return Task.FromResult<object?>(result);
    }
}

/// <summary>Arguments of the repo command tool.</summary>
public sealed class RepoCommandArgs
{
    [Description("A FolderShortcut card id, or a folder inside one (only folders pinned as FolderShortcut cards are allowed).")]
    public required string Folder { get; init; }

    [Description("One command without a shell, e.g. 'git status', 'git log -5 --oneline', 'dotnet build' or 'dotnet test'.")]
    [StringLength(2000, MinimumLength = 1)]
    public required string Command { get; init; }

    [Description("Stop the command after this many seconds (capped by Settings).")]
    [Range(1, 3600)]
    public int? TimeoutSeconds { get; init; }
}

/// <summary>
/// maswadda_repo_command: one allowlisted command (Settings: programs, read-only git) in a folder pinned as a
/// FolderShortcut card, without a shell, with a timeout and truncated output. Read-only git runs as a read tool;
/// anything else (builds, tests) is a write tool and passes the confirmation.
/// </summary>
public sealed class RepoCommandTool(
    McpToolServices services,
    McpBoardService boards,
    ISettingsService settings,
    IRepoCommandRunner? runner = null) : McpTool<RepoCommandArgs>(services)
{
    private static readonly HashSet<string> ReadOnlyGit = new(StringComparer.Ordinal) { "status", "diff", "log", "show", "ls-files", "grep", "blame" };

    public override string Name => "maswadda_repo_command";

    public override string Description =>
        "Run one allowlisted command (no shell: no pipes, redirection or &&) in a folder pinned on a board as a " +
        "FolderShortcut card: read-only git (status, diff, log, show, ls-files, grep, blame) or the build/test programs " +
        "allowed in Maswadda's settings. Returns exit code, duration and output (long output is cut in the middle).";

    public override McpToolAccess Access => McpToolAccess.Write;

    protected override TimeSpan Timeout => TimeSpan.FromSeconds(Math.Clamp(settings.Current.McpRepoCommandTimeoutSeconds, 5, 3600) + 15);

    public IReadOnlyList<string> AllowedPrograms =>
        [.. settings.Current.McpRepoCommandPrograms.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    protected override McpToolAccess AccessFor(RepoCommandArgs args)
    {
        string[] words = args.Command.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 && Path.GetFileNameWithoutExtension(words[0]).Equals("git", StringComparison.OrdinalIgnoreCase) && ReadOnlyGit.Contains(words[1])
            ? McpToolAccess.Read
            : McpToolAccess.Write;
    }

    protected override string Summarize(RepoCommandArgs args) => $"Run '{args.Command}' in {args.Folder}.";

    protected override async Task<object?> ExecuteAsync(RepoCommandArgs args, McpCallContext context, CancellationToken ct)
    {
        IRepoCommandRunner run = runner ?? throw McpToolException.Unavailable("Repo commands are not available in this build.");
        string program = Path.GetFileNameWithoutExtension(args.Command.Trim().Split(' ', 2)[0]);
        IReadOnlyList<string> allowed = AllowedPrograms;
        if (!allowed.Contains(program, StringComparer.OrdinalIgnoreCase))
        {
            throw new McpToolException(McpToolErrorCode.PermissionDenied,
                $"'{program}' is not allowed. Allowed programs: {string.Join(", ", allowed)} (Settings → MCP → Repo command programs).");
        }

        string folder = await ResolveFolderAsync(args.Folder, ct).ConfigureAwait(false);
        int limit = Math.Clamp(settings.Current.McpRepoCommandTimeoutSeconds, 5, 3600);
        TimeSpan timeout = TimeSpan.FromSeconds(Math.Min(args.TimeoutSeconds ?? limit, limit));
        RepoCommandResult result = await run.RunAsync(folder, args.Command.Trim(), allowed, timeout, ct).ConfigureAwait(false);
        if (result.Refused)
        {
            throw new McpToolException(McpToolErrorCode.PermissionDenied, result.Output);
        }

        return new
        {
            folder,
            command = args.Command.Trim(),
            exit_code = result.ExitCode,
            timed_out = result.TimedOut,
            seconds = Math.Round(result.Duration.TotalSeconds, 1),
            output = result.Output
        };
    }

    /// <summary>The folder of a FolderShortcut card, or a folder inside one; anything else is refused.</summary>
    public async Task<string> ResolveFolderAsync(string folder, CancellationToken ct)
    {
        List<string> roots = [];
        foreach (Board board in await boards.GetBoardsAsync(ct).ConfigureAwait(false))
        {
            BoardSnapshot snapshot = await boards.LoadAsync(board.Id, ct).ConfigureAwait(false);
            foreach (CanvasItem card in snapshot.Items.Where(i => i.ItemType == CanvasItemType.FolderShortcut && !string.IsNullOrWhiteSpace(i.FilePath)))
            {
                if (Guid.TryParse(folder, out Guid id) && id == card.Id)
                {
                    return Normalize(card.FilePath!);
                }

                roots.Add(Normalize(card.FilePath!));
            }
        }

        if (Guid.TryParse(folder, out _))
        {
            throw McpToolException.NotFound($"No FolderShortcut card with id {folder}.");
        }

        string full;
        try
        {
            full = Normalize(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw McpToolException.Invalid($"'{folder}' is not a valid folder path.");
        }

        string? root = roots.FirstOrDefault(r => full.Equals(r, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (root is null)
        {
            throw new McpToolException(McpToolErrorCode.PermissionDenied,
                $"'{folder}' is not inside a folder pinned as a FolderShortcut card. Pin the repository folder on a board first.");
        }

        return Directory.Exists(full) ? full : throw McpToolException.NotFound($"Folder '{full}' does not exist.");
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
