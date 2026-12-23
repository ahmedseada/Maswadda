using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Mcp.Import;

/// <summary>The cards an import placed.</summary>
public sealed record ImportPlacement(Guid BoardId, Guid MainCardId, IReadOnlyList<Guid> CardIds);

/// <summary>
/// Pulls a Hugging Face model card or dataset README, a GitHub README or file, a Kaggle dataset page or an Internet
/// Archive item onto the canvas as cards (L3.23): a Markdown (or code) card, a Link card to the source and a file tree.
/// </summary>
public sealed class RemoteImportService
{
    private const int MaxBodyCharacters = 40_000;
    private const int MaxTreeFiles = 200;

    private readonly HttpClient _http;
    private readonly McpBoardService _boards;
    private readonly IOperationTracker? _operations;

    public RemoteImportService(HttpClient http, McpBoardService boards, IOperationTracker? operations = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _boards = boards ?? throw new ArgumentNullException(nameof(boards));
        _operations = operations;
    }

    public async Task<ImportedDocument> FetchAsync(ImportSource source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        using IOperationHandle? op = _operations?.Begin("Import", source.PageUrl.ToString(), 10);
        try
        {
            IReadOnlyList<string> urls = PlannedRequests(source);
            ImportedDocument document = source.Kind switch
            {
                ImportSourceKind.HuggingFaceModel => ImportParsers.HuggingFaceModel(source,
                    await GetAsync(urls[0], ct).ConfigureAwait(false), await TryGetAsync(urls[1], ct).ConfigureAwait(false)),
                ImportSourceKind.HuggingFaceDataset => ImportParsers.HuggingFaceDataset(source,
                    await GetAsync(urls[0], ct).ConfigureAwait(false), await TryGetAsync(urls[1], ct).ConfigureAwait(false)),
                ImportSourceKind.GitHubRepository => ImportParsers.GitHubRepository(source,
                    await GetAsync(urls[0], ct).ConfigureAwait(false), await TryGetAsync(urls[1], ct, "application/vnd.github.raw").ConfigureAwait(false)),
                ImportSourceKind.GitHubFile => ImportParsers.GitHubFile(source, await GetAsync(urls[0], ct).ConfigureAwait(false)),
                ImportSourceKind.KaggleDataset => ImportParsers.KaggleDataset(source, await GetAsync(urls[0], ct).ConfigureAwait(false)),
                _ => ImportParsers.InternetArchiveItem(source, await GetAsync(urls[0], ct).ConfigureAwait(false))
            };
            op?.Complete(document.Title);
            return document;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            op?.Fail(ex.Message, ex);
            throw;
        }
    }

    /// <summary>Exactly what <see cref="FetchAsync"/> requests, in order, so the user sees it before anything is fetched.</summary>
    public static IReadOnlyList<string> PlannedRequests(ImportSource source) => source.Kind switch
    {
        ImportSourceKind.HuggingFaceModel => [$"https://huggingface.co/api/models/{source.Id}?blobs=true", $"https://huggingface.co/{source.Id}/raw/main/README.md"],
        ImportSourceKind.HuggingFaceDataset => [$"https://huggingface.co/api/datasets/{source.Id}", $"https://huggingface.co/datasets/{source.Id}/raw/main/README.md"],
        ImportSourceKind.GitHubRepository => [$"https://api.github.com/repos/{source.Id}", $"https://api.github.com/repos/{source.Id}/readme"],
        ImportSourceKind.GitHubFile => [$"https://raw.githubusercontent.com/{source.Id}/{Uri.EscapeDataString(source.Ref ?? "HEAD")}/{EscapePath(source.FilePath ?? string.Empty)}"],
        ImportSourceKind.KaggleDataset => [source.PageUrl.ToString()],
        _ => [$"https://archive.org/metadata/{Uri.EscapeDataString(source.Id)}"]
    };

    /// <summary>The cards <see cref="PlaceOnBoardAsync"/> would add, for the preview.</summary>
    public static string DescribeCards(ImportedDocument document)
    {
        bool isCode = document.CodeLanguage is not null && document.CodeLanguage != "markdown";
        var lines = new List<string>
        {
            $"• {(isCode ? $"Code card ({document.CodeLanguage})" : "Markdown card")} \"{document.Title}\" ({(document.Body?.Length ?? 0):N0} characters{(document.Facts.Count > 0 ? $", {document.Facts.Count} facts" : string.Empty)})",
            $"• Link card to {document.Source.PageUrl}"
        };
        if (document.Files.Count > 0)
        {
            lines.Add($"• File tree card ({Math.Min(document.Files.Count, MaxTreeFiles)} of {document.Files.Count} files)");
        }

        return string.Join('\n', lines);
    }

    /// <summary>Places the document: a Markdown or code card, a Link card to the source and a file tree, connected.</summary>
    public async Task<ImportPlacement> PlaceOnBoardAsync(ImportedDocument document, Guid? boardId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        Board board = await _boards.ResolveBoardAsync(boardId, ct).ConfigureAwait(false);
        BoardSnapshot snapshot = await _boards.LoadAsync(board.Id, ct).ConfigureAwait(false);
        (double x, double y) = McpBoardService.NextFreeSpot(snapshot.Items);
        bool isCode = document.CodeLanguage is not null && document.CodeLanguage != "markdown";
        (CanvasItem main, _) = await _boards.UpsertCardAsync(board.Id, new CardUpsertRequest
        {
            Type = CanvasItemType.Code,
            CodeLanguage = document.CodeLanguage ?? "markdown",
            Title = document.Title,
            Text = isCode ? Trim(document.Body) : MainMarkdown(document),
            X = x,
            Y = y,
            Width = 460,
            Height = 360
        }, ct).ConfigureAwait(false);

        List<Guid> ids = [main.Id];
        (CanvasItem link, _) = await _boards.UpsertCardAsync(board.Id, new CardUpsertRequest
        {
            Type = CanvasItemType.Link,
            Title = $"{Label(document.Source.Kind)}: {document.Source.Id}",
            Text = document.Source.PageUrl.ToString(),
            X = x + 500,
            Y = y
        }, ct).ConfigureAwait(false);
        await _boards.ConnectAsync(board.Id, main.Id, link.Id, "source", ConnectionStyle.Curved, ct).ConfigureAwait(false);
        ids.Add(link.Id);

        if (document.Files.Count > 0)
        {
            (CanvasItem tree, _) = await _boards.UpsertCardAsync(board.Id, new CardUpsertRequest
            {
                Type = CanvasItemType.TreeView,
                Title = $"Files ({document.Files.Count})",
                Text = FileTree(document.Files),
                X = x + 500,
                Y = y + 170,
                Height = 300
            }, ct).ConfigureAwait(false);
            await _boards.ConnectAsync(board.Id, main.Id, tree.Id, "files", ConnectionStyle.Curved, ct).ConfigureAwait(false);
            ids.Add(tree.Id);
        }

        _boards.NotifyChanged(board.Id, "import", ids);
        return new ImportPlacement(board.Id, main.Id, ids);
    }

    public static string MainMarkdown(ImportedDocument document)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(document.Title).AppendLine();
        foreach (string fact in document.Facts)
        {
            sb.Append("- ").AppendLine(fact);
        }

        sb.Append("- Source: ").AppendLine(document.Source.PageUrl.ToString());
        if (!string.IsNullOrWhiteSpace(document.Body))
        {
            sb.AppendLine().AppendLine(Trim(document.Body));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Files as tree_view lines (folders indented by two spaces), sizes after the names.</summary>
    public static string FileTree(IReadOnlyList<ImportedFile> files)
    {
        var sb = new StringBuilder();
        var opened = new List<string>();
        foreach (ImportedFile file in files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Take(MaxTreeFiles))
        {
            string[] parts = file.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int common = 0;
            while (common < opened.Count && common < parts.Length - 1 && opened[common] == parts[common])
            {
                common++;
            }

            opened.RemoveRange(common, opened.Count - common);
            for (int i = common; i < parts.Length - 1; i++)
            {
                sb.Append(' ', i * 2).Append(parts[i]).AppendLine("/");
                opened.Add(parts[i]);
            }

            sb.Append(' ', (parts.Length - 1) * 2).Append(parts[^1]);
            if (file.SizeBytes is { } size)
            {
                sb.Append(" (").Append(ImportParsers.FormatBytes(size)).Append(')');
            }

            sb.AppendLine();
        }

        if (files.Count > MaxTreeFiles)
        {
            sb.Append("… ").Append(files.Count - MaxTreeFiles).AppendLine(" more files");
        }

        return sb.ToString().TrimEnd();
    }

    private async Task<string> GetAsync(string url, CancellationToken ct, string? accept = null) =>
        await TryGetAsync(url, ct, accept, required: true).ConfigureAwait(false) ?? string.Empty;

    private async Task<string?> TryGetAsync(string url, CancellationToken ct, string? accept = null, bool required = false)
    {
        var uri = new Uri(url);
        if (!WebUrlPolicy.IsPublicHttpUrl(uri))
        {
            throw new InvalidOperationException($"Refusing to fetch {url}.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (accept is not null)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        }

        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        if (!required)
        {
            return null;
        }

        throw response.StatusCode switch
        {
            HttpStatusCode.NotFound => new InvalidOperationException($"Not found: {url}. Check the link (private repositories and gated models need a sign-in Maswadda does not have)."),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new InvalidOperationException($"{url} needs a sign-in or is rate-limited ({(int)response.StatusCode})."),
            _ => new InvalidOperationException($"{url} answered {(int)response.StatusCode} {response.ReasonPhrase}.")
        };
    }

    private static string EscapePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static string Trim(string? text)
    {
        string value = (text ?? string.Empty).Trim();
        return value.Length <= MaxBodyCharacters ? value : value[..MaxBodyCharacters] + "\n\n… (cut; open the source for the rest)";
    }

    private static string Label(ImportSourceKind kind) => kind switch
    {
        ImportSourceKind.HuggingFaceModel => "Hugging Face model",
        ImportSourceKind.HuggingFaceDataset => "Hugging Face dataset",
        ImportSourceKind.GitHubRepository => "GitHub",
        ImportSourceKind.GitHubFile => "GitHub file",
        ImportSourceKind.KaggleDataset => "Kaggle dataset",
        _ => "Internet Archive"
    };
}
