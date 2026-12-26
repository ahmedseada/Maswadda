using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Calendar;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>Cuts what a program writes into plain lines: UTF-8, without colour codes, and never more than some thousand characters in one.</summary>
internal sealed partial class OutputLines
{
    private const int MaxLine = 4_000;

    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _rest = new();

    /// <summary>The last line has no end yet: a question such as "Continue? ", or a line still being written.</summary>
    public bool HasRest => _rest.Length > 0;

    /// <summary>That line as it is now.</summary>
    public string Rest => Clean(_rest.ToString());

    public void Add(ReadOnlySpan<byte> bytes, List<string> lines)
    {
        char[] chars = new char[_decoder.GetCharCount(bytes, flush: false)];
        _decoder.GetChars(bytes, chars, flush: false);
        ReadOnlySpan<char> text = chars;
        while (text.Length > 0)
        {
            int end = text.IndexOf('\n');
            _rest.Append(end < 0 ? text : text[..end]);
            if (end < 0)
            {
                // Output without line ends must not fill the memory.
                if (_rest.Length > MaxLine * 4)
                {
                    Flush(lines);
                }

                return;
            }

            Flush(lines);
            text = text[(end + 1)..];
        }
    }

    public void Flush(List<string> lines)
    {
        lines.Add(Rest);
        _rest.Clear();
    }

    private static string Clean(string written)
    {
        string line = Escape().Replace(written, string.Empty).TrimEnd('\r');

        // A progress line writes over itself: only its last state counts.
        line = line[(line.LastIndexOf('\r') + 1)..];
        string clean = OutsideText.Clean(line, MaxLine, keepLines: true);
        int indent = line.AsSpan().IndexOfAnyExcept(' ', '\t');
        return indent > 0 && clean.Length > 0 ? string.Concat(line.AsSpan(0, Math.Min(indent, MaxLine)), clean) : clean;
    }

    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])")]
    private static partial Regex Escape();
}
