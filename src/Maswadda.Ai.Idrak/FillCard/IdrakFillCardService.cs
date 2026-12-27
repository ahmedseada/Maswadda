using System.Text.Encodings.Web;
using System.Text.Json;
using Idrak.Text.Abstractions;
using Maswadda.Ai.Idrak.CodeHelp;
using Maswadda.Application.Ai;
using Maswadda.Application.FillCard;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Ai.Idrak.FillCard;

/// <summary>
/// <see cref="IFillCardPort"/> on the chat model the user chose (Idrak's <c>ChatGenerator.StreamAsync</c>); fields are read with
/// Idrak's <c>JsonRepairs</c>. The pad persona is left out: it must not change what a card's form asks for.
/// </summary>
public class IdrakFillCardService(IdrakAiContext ai) : IdrakAiServiceBase(ai), IFillCardPort
{
    // The template's markers.
    private const int Reserve = 64;

    // Room for the new words of a request beside what the card holds.
    private const int LeastAnswer = 200;

    // As the other prose features: a phrase written this many times in a row ends the reply.
    private const int LoopStop = 4;

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <inheritdoc />
    public Task<AiResult<FillCardReply>> WriteAsync(FillCardRequest request, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Task.FromResult(AiResult<FillCardReply>.Fail("Say what the card should hold."));
        }

        if (IdrakChatCardService.IsGone(request.ModelPath))
        {
            return Task.FromResult(AiResult<FillCardReply>.Fail("The model chosen here is not installed any more. Choose another one."));
        }

        return RunAsync(AiFeatureId.FillCard, null, async run =>
        {
            using CodeHelpChat chat = await OpenAsync(run, request.ModelPath).ConfigureAwait(false);
            string system = FillCardPrompt.System(request);
            string user = FillCardPrompt.User(request);
            int room = Math.Min(chat.Context / 2, chat.Context - chat.CountTokens(system) - chat.CountTokens(user) - Reserve);
            int needed = LeastAnswer + (request.Current is null ? 0 : chat.CountTokens(request.Current));
            if (room < needed)
            {
                return AiResult<FillCardReply>.Fail(
                    $"This is too long to do in one go ({chat.Name} reads and writes {chat.Context:N0} tokens together here). Ask for less, or make the card shorter first.");
            }

            run.Report(50, "Writing");
            (string reply, string? reason) = await chat.AskAsync(system, user, room, preview).ConfigureAwait(false);
            (string text, string? problem, bool isMended) = Read(request.Form, reply);
            problem = reason switch
            {
                "length" => "The answer did not end in the room it had, so it is not whole.",
                "repetition" => "The model began to repeat itself, so it was stopped.",
                _ => problem
            };
            string? notice = (chat.HasChatTemplate, isMended) switch
            {
                (false, _) => $"{chat.Name} has no chat template, so it may not follow instructions. A model with \"Instruct\" in its name usually does.",
                (_, true) => "The answer was not quite valid JSON and was mended before it was read. Compare it with what you asked for.",
                _ => null
            };
            return AiResult<FillCardReply>.Ok(new FillCardReply(text, chat.Name, problem, notice));
        }, ct, hasOwnModel: request.ModelPath is not null);
    }

    /// <summary>Loads the model for the run; tests answer from a script instead.</summary>
    protected virtual async Task<CodeHelpChat> OpenAsync(AiRun run, string? modelPath)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new LeasedCodeHelpChat(await run.LeaseTextAsync(modelPath).ConfigureAwait(false), Ai, run.Token, LoopStop);
    }

    private static (string Text, string? Problem, bool IsMended) Read(FillForm form, string reply)
    {
        string text = reply.ReplaceLineEndings("\n").Trim('\n').TrimEnd();
        if (form == FillForm.Json)
        {
            return JsonRepairs.Parse(reply) is { Json: { } json } read ? (json.ToJsonString(Readable), null, read.Repaired) : (text, "The answer is not JSON.", false);
        }

        // Markdown can hold code blocks of its own, so only one around everything is taken off.
        bool isFenced = text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal);
        return (form == FillForm.Code || (isFenced && text.Split("\n```").Length == 2) ? StagedWriterPrompts.ExtractCode(text).TrimEnd() : text, null, false);
    }
}
