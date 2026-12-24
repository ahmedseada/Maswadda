using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak.Proposals;

/// <summary>
/// "Meeting page…" (V9): the speech model writes the recording down with times (<see cref="ISpatialAudioWorkflowPort"/>, Idrak's
/// <c>ISpeechRecognizer.Transcribe</c>), then the chat model reads it part by part. Every sentence has a number, so an item
/// can say where it was said.
/// </summary>
public partial class IdrakMeetingPageService(IdrakAiContext ai, ISpatialAudioWorkflowPort speech) : IdrakProposalServiceBase(ai), IMeetingPagePort
{
    private const int MaxTokens = 900;

    private const string Rules =
        """
        Read this part of a meeting's transcript. Every sentence starts with its number, such as [7]. List the main points, every decision and every task:
        "point": the main things that were talked about, in 2 to 5 short lines. "decision": what was decided. "task": what somebody still has to do.
        "at" is the number of the sentence it comes from. For a task, "who" is the person's name and "when" the date words, both copied from the transcript, or "".
        Never invent anything. Answer with JSON only.
        """;

    // Small models answer in the language of the example, so there is one for each.
    private const string English =
        """
        Example transcript: "[7] Welcome everybody. [8] The hall is too small for us. [9] So we take the big hall. [10] Lina books it by Monday."
        Example answer: {"items":[{"kind":"point","text":"The hall is too small","at":8},{"kind":"decision","text":"Take the big hall","at":9},{"kind":"task","text":"Book the big hall","who":"Lina","when":"Monday","at":10}]}
        """;

    private const string Arabic =
        """
        Example transcript: "[7] أهلا بالجميع. [8] القاعة صغيرة علينا. [9] إذن نأخذ القاعة الكبيرة. [10] لينا تحجزها قبل يوم الاثنين."
        Example answer: {"items":[{"kind":"point","text":"القاعة صغيرة","at":8},{"kind":"decision","text":"أخذ القاعة الكبيرة","at":9},{"kind":"task","text":"حجز القاعة الكبيرة","who":"لينا","when":"يوم الاثنين","at":10}]}
        """;

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<MeetingItem>>> WriteAsync(string audioPath, IProgress<string>? progress = null, CancellationToken ct = default) =>
        RunAsync(AiFeatureId.MeetingPage, Path.GetFileName(audioPath), async run =>
        {
            progress?.Report("Writing down what is said… A long recording takes a while.");
            run.Report(8, "Writing down what is said");
            AiResult<IReadOnlyList<TimestampedTranscriptSegment>> transcript = await speech.TranscribeWithTimestampsAsync(audioPath, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!transcript.IsSuccess)
            {
                return new AiResult<IReadOnlyList<MeetingItem>>(transcript.Status, null, transcript.Message) { MissingModelKey = transcript.MissingModelKey };
            }

            Dictionary<int, TimestampedTranscriptSegment> said = transcript.Value!.Select((s, i) => (Number: i + 1, Segment: s)).ToDictionary(s => s.Number, s => s.Segment);
            string text = string.Join('\n', said.Select(s => $"[{s.Key}] {s.Value.Text}"));
            progress?.Report("Loading the chat model…");
            using ProposalChat chat = await OpenAsync(run).ConfigureAwait(false);
            string system = $"{Rules}\n{(ScriptDriftGuard.IsPrimarilyArabic(text) ? Arabic : English)}";
            var found = new List<MeetingItem>();
            int last = 0;
            await ForEachPartAsync(run, chat, text, system, MaxTokens, progress, async part =>
            {
                // A part can begin in the middle of the sentence before its first number.
                HashSet<int> numbers = [.. Numbers().Matches(part).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Append(last)];
                var words = new NoteWords(Numbers().Replace(part, " "));
                found.AddRange(await AskListAsync(chat, system, $"Transcript:\n{part}", MaxTokens, entry => Read(entry, words, n => numbers.Contains(n) ? said.GetValueOrDefault(n) : null)).ConfigureAwait(false));
                last = numbers.Max();
            }).ConfigureAwait(false);

            List<MeetingItem> items = [.. found.DistinctBy(i => (i.Kind, i.Text.ToUpperInvariant()))];
            return items.Count > 0
                ? AiResult<IReadOnlyList<MeetingItem>>.Ok(items)
                : AiResult<IReadOnlyList<MeetingItem>>.Fail($"The model found nothing for a meeting page in this recording. {TryAnother}");
        }, ct);

    private static MeetingItem? Read(JsonNode entry, NoteWords words, Func<int, TimestampedTranscriptSegment?> sentence)
    {
        MeetingItemKind? kind = TextOf(entry, "kind", "type")?.ToUpperInvariant() switch
        {
            "POINT" or "SUMMARY" => MeetingItemKind.Point,
            "DECISION" => MeetingItemKind.Decision,
            "TASK" => MeetingItemKind.Task,
            _ => null
        };
        if (kind is not { } known || TextOf(entry, "text") is not { } text || !words.HasAWordOf(text))
        {
            return null;
        }

        // A sentence that shares no word with the item is not where it was said: better no time than a wrong one.
        TimestampedTranscriptSegment? at = int.TryParse(TextOf(entry, "at")?.Trim('[', ']'), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? sentence(number) : null;
        bool isThere = at is not null && new NoteWords(at.Text).HasAWordOf(text);
        TimeSpan? moment = isThere ? TimeSpan.FromSeconds(Math.Floor(at!.StartSeconds)) : null;

        // With a known sentence, the name and the date must be said there or next to it: models take them from another task.
        NoteWords near = isThere ? new NoteWords(string.Join(' ', new[] { sentence(number - 1), at, sentence(number + 1) }.Select(s => s?.Text))) : words;
        string? when = Said("when");
        if (known == MeetingItemKind.Task && DateWords.IsOver(when))
        {
            return null;
        }

        return known == MeetingItemKind.Task
            ? new MeetingItem(known, text.ReplaceLineEndings(" "), Said("who"), when, moment)
            : new MeetingItem(known, text.ReplaceLineEndings(" "), null, null, moment);

        string? Said(string name) => TextOf(entry, name) is { } value && near.Has(value) ? value : null;
    }

    [GeneratedRegex(@"\[(\d{1,6})\]")]
    private static partial Regex Numbers();
}
