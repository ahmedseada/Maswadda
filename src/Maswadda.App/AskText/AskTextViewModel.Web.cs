using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;

namespace Maswadda.App.AskText;

/// <content>Link cards: "Summarize Page" and "Ask This Page…".</content>
public sealed partial class AskTextViewModel
{
    public const string SummarizePageAction = "link.summarizePage";
    public const string AskPageAction = "link.ask";

    // About what the smallest chat models read at once (4,096 tokens).
    private const int LongPageCharacters = 12_000;

    private void AddPageActions(LinkElementViewModel link, ActionList actions)
    {
        Add(actions, SummarizePageAction, "Summarize Page", 10, new AsyncRelayCommand(() => SummarizePageAsync(link)), "Read the page and sum it up in a few points");
        Add(actions, AskPageAction, "Ask This Page…", 11, new RelayCommand(() => OpenFor(link)), "Ask a question; the answer comes from the page's text");
    }

    private Task SummarizePageAsync(LinkElementViewModel link)
    {
        OpenFor(link);
        return Live is not null ? Task.CompletedTask : RunAsync($"Summary: {link.Title}", async (text, live, ct) =>
        {
            string page = text.Parts[0].Text;
            AiResult<string> summary = await _assistant.SummarizeAsync([page], live, ct);
            return summary.Value is { } written
                ? AiResult<LongTextAnswer>.Ok(new LongTextAnswer(written.Trim(), [],
                    page.Length > LongPageCharacters ? "This page is long: the summary may cover only its first part. Ask a question to search all of it." : null))
                : AiResult<LongTextAnswer>.Fail(summary.Message ?? "The page could not be summarized.");
        });
    }

    private async Task<AiResult<AskedText>> LoadPageAsync(LinkElementViewModel link, IProgress<string> progress, CancellationToken ct)
    {
        progress.Report($"Reading {link.LinkHost}…");
        AiResult<string> page = await _webPages.ReadAsync(link.Url, ct);
        return page.Value is { } text
            ? AiResult<AskedText>.Ok(new AskedText([new LongTextPart(link.LinkHost, text, LongTextPlace.Passage)], null, _ => _preview!.Open(link)))
            : AiResult<AskedText>.Fail(page.Message ?? "The page could not be read.");
    }
}
