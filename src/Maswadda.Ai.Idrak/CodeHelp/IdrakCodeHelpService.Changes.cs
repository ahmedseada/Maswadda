using System.Text;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;

namespace Maswadda.Ai.Idrak.CodeHelp;

/// <summary>C9: one question per changed file (a long change in parts, cut by Idrak), then one for the commit message.</summary>
public partial class IdrakCodeHelpService
{
    /// <summary>The parts read of one file; the card says when a file was longer.</summary>
    private const int MaxParts = 4;

    private const int SentenceTokens = 160;

    private const int CommitTokens = 256;

    /// <summary>
    /// Idrak reads the question in pieces of this many tokens. Its own choice filled an 8 GB GPU on a long change: Qwen3-8B
    /// finished 0 of 6 runs and Qwen2.5-Coder-7B 3 of 6; with 256 both finished 3 of 3, no slower.
    /// </summary>
    private const int PrefillChunk = 256;

    private const string AboutOneFile =
        "You tell the owner of a project what changed in one file. In the change, a line that starts with + was added and a line that starts with - was removed; other lines are there to find the place. "
        + "Say in one or two short sentences of plain English what is different now, for a reader who does not see the lines: name the function, the value or the text that changed, and do not mention the signs + and -. "
        + "Use only what the change shows, and do not guess why it was made. Return only the sentences.";

    private const string AboutNewFile =
        "You tell the owner of a project what a new file is. Say in one or two short sentences of plain English what is in it and what it is for. Use only what the file shows. Return only the sentences.";

    private const string AboutCommit =
        "You write a git commit message in English for the changes in the list. The first line says what was done, starts with a verb like \"Add\" or \"Fix\", and has at most 70 characters. "
        + "If there is more to say, leave one line empty and add at most four short lines that start with \"- \". Use only what the list says. Return only the message.";

    /// <inheritdoc />
    public Task<AiResult<ChangeSummary>> SummarizeChangesAsync(FolderChanges changes, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return RunAsync(AiFeatureId.WhatChanged, null, async run =>
        {
            using CodeHelpChat chat = await OpenAsync(run).ConfigureAwait(false);
            var leftOut = new List<string>(changes.NotRead);
            var done = new List<(FileChange File, string Text)>();
            var written = new StringBuilder();
            foreach (FileChange file in changes.Files)
            {
                run.Token.ThrowIfCancellationRequested();
                run.Report(45 + (45.0 * done.Count / changes.Files.Count), $"File {done.Count + 1} of {changes.Files.Count}");
                string head = $"{written}{file.Path}: ";
                string what = await AboutFileAsync(chat, file, leftOut, Shown(preview, head)).ConfigureAwait(false);
                done.Add((file, what));
                written.Append(file.Path).Append(": ").Append(what).Append('\n');
            }

            run.Report(92, "Writing the commit message");
            string message = await CommitMessageAsync(chat, done, leftOut, Shown(preview, $"{written}\n")).ConfigureAwait(false);
            string? notice = chat.HasChatTemplate ? null : NoTemplate(chat.Name);
            return message.Length == 0
                ? AiResult<ChangeSummary>.Fail($"The model wrote no commit message. {TryAnother} {notice}".TrimEnd())
                : AiResult<ChangeSummary>.Ok(new ChangeSummary(done, message, leftOut, chat.Name, notice));
        }, ct);
    }

    private static async Task<string> AboutFileAsync(CodeHelpChat chat, FileChange file, List<string> leftOut, IProgress<string>? preview)
    {
        if (file.Text.Trim().Length == 0)
        {
            // Nothing for a model to read: git already said it.
            return file.Kind == FileChangeKind.Modified ? "only line ends or file rights changed" : string.Empty;
        }

        (string system, string about, string task) = file.Kind == FileChangeKind.Added
            ? (AboutNewFile, $"The new file {file.Path}", "What is this file?")
            : (AboutOneFile, $"The change in {file.Path}", "What is different now?");
        int room = Math.Max(32, chat.Context - SentenceTokens - chat.CountTokens(system) - chat.CountTokens(about) - (2 * Reserve));
        IReadOnlyList<string> parts = TextParts.OfLines(file.Text, room, chat.CountTokens);
        if (parts.Count > MaxParts)
        {
            leftOut.Add($"{file.Path}: only the first {MaxParts} of {parts.Count} parts were read");
        }

        var said = new StringBuilder();
        for (int i = 0; i < Math.Min(parts.Count, MaxParts); i++)
        {
            string fence = StagedWriterPrompts.Fence(parts[i]);
            string user = $"{about}{(parts.Count == 1 ? string.Empty : " (one part of a long change)")}:\n{fence}\n{parts[i]}\n{fence}\n\n{task}";
            (string text, string? reason) = await chat.AskAsync(system, user, SentenceTokens, Shown(preview, said.ToString()), PrefillChunk).ConfigureAwait(false);
            said.Append(OneLine(text)).Append(reason == "length" ? "… " : " ");
        }

        string all = said.ToString().Trim();
        return all.Length == 0 ? "the model said nothing about it" : all;
    }

    private static async Task<string> CommitMessageAsync(CodeHelpChat chat, IReadOnlyList<(FileChange File, string Text)> files, List<string> leftOut, IProgress<string>? preview)
    {
        int room = chat.Context - CommitTokens - chat.CountTokens(AboutCommit) - Reserve;
        var list = new StringBuilder();
        int used = 0;
        foreach ((FileChange file, string what) in files)
        {
            string line = $"File {file.Path}, {ChangeCardText.Word(file)}. {what}\n";
            if (used > 0 && chat.CountTokens(list + line) > room)
            {
                leftOut.Add($"The commit message was written from the first {used} of {files.Count} files");
                break;
            }

            list.Append(line);
            used++;
        }

        (string text, string? reason) = await chat.AskAsync(AboutCommit, $"{list}\nWrite one commit message for all of this. Do not repeat the list.", CommitTokens, preview, PrefillChunk).ConfigureAwait(false);
        string message = StagedWriterPrompts.ExtractCode(text).Trim();
        return reason == "length" ? $"{message}…" : message;
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Shows what is being written after what is already there.</summary>
    private static IProgress<string>? Shown(IProgress<string>? preview, string before) => preview is null ? null : new After(preview, before);

    private sealed class After(IProgress<string> preview, string before) : IProgress<string>
    {
        public void Report(string value) => preview.Report(before + value);
    }
}
