using System.Text;
using Idrak.Abstraction.Generation;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Shows what Idrak streams: the reasoning and the answer, each whole at every piece. With <paramref name="isHidden"/>
/// (<see cref="IdrakChat.StartsInReasoning"/>) nothing is shown, because Idrak then streams the reasoning as the answer.
/// </summary>
public sealed class LiveAnswer(IProgress<string>? preview, bool isHidden = false)
{
    private readonly IProgress<string>? _preview = isHidden ? null : preview;
    private readonly StringBuilder _reasoning = new();
    private readonly StringBuilder _answer = new();
    private bool _calledTool;

    /// <summary>Takes the next piece and shows what there is.</summary>
    public void Add(ChatDelta piece)
    {
        if (!string.IsNullOrEmpty(piece.Thinking))
        {
            Append(_reasoning, piece.Thinking);
            (_preview as IAnswerPreview)?.ReportReasoning(_reasoning.ToString().Trim());
        }

        if (!string.IsNullOrEmpty(piece.Content))
        {
            Append(_answer, piece.Content);
            _preview?.Report(IdrakChat.StripThinking(_answer.ToString()));
        }

        _calledTool |= piece.ToolCalls.Count > 0;
    }

    // What the model writes after a tool call is a new paragraph.
    private void Append(StringBuilder text, string piece)
    {
        if (_calledTool)
        {
            _calledTool = false;
            foreach (StringBuilder before in new[] { _reasoning, _answer }.Where(t => t.Length > 0))
            {
                before.Append("\n\n");
            }
        }

        text.Append(piece);
    }
}
