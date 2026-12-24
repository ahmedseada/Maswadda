using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.CodeHelp;

namespace Maswadda.Tests.CodeHelp;

/// <summary>The code help adapter with answers from a list. A word counts as one token.</summary>
internal sealed class ScriptedCodeHelp(IdrakAiContext ai, ScriptedCodeHelp.Chat chat) : IdrakCodeHelpService(ai)
{
    protected override Task<CodeHelpChat> OpenAsync(AiRun run) => Task.FromResult<CodeHelpChat>(chat);

    internal sealed class Chat(params string[] answers) : CodeHelpChat
    {
        private readonly Queue<string> _answers = new(answers);

        public List<(string System, string User)> Questions { get; } = [];

        public List<int> PrefillChunks { get; } = [];

        public string DoneReason { get; init; } = "stop";

        public bool Template { get; init; } = true;

        public int Room { get; init; } = 2000;

        public override string Name => "Test-Model";

        public override bool HasChatTemplate => Template;

        public override int Context => Room;

        public override int CountTokens(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

        public override Task<(string Text, string? DoneReason)> AskAsync(string system, string user, int maxTokens, IProgress<string>? preview, int prefillChunk = 0)
        {
            Questions.Add((system, user));
            PrefillChunks.Add(prefillChunk);
            string answer = _answers.Dequeue();
            preview?.Report(answer);
            return Task.FromResult<(string, string?)>((answer, DoneReason));
        }
    }
}
