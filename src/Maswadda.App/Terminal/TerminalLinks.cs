using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.App.Terminal;

/// <summary>A web address on the screen and the cells it covers, both ends included.</summary>
public sealed record TerminalLink(string Address, int StartRow, int StartColumn, int EndRow, int EndColumn);

/// <summary>Finds the web address under a cell: one the program marked (OSC 8), or one that is simply written there.</summary>
public static partial class TerminalLinks
{
    private const int MaxRows = 20; // of one wrapped line

    /// <summary>Only web pages open from the terminal: any other scheme could start a program.</summary>
    public static bool IsWebAddress(string address) =>
        address.Length <= 4096 && Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    public static TerminalLink? Find(TerminalScreenBuffer buffer, int row, int column)
    {
        lock (buffer.SyncRoot)
        {
            TerminalCell[] line = buffer.GetLineUnsafe(row);
            if (column < 0 || column >= line.Length)
            {
                return null;
            }

            ushort marked = line[column].Link;
            if (buffer.GetLinkAddress(marked) is { } address)
            {
                int start = column;
                int end = column;
                while (start > 0 && line[start - 1].Link == marked)
                {
                    start--;
                }

                while (end < line.Length - 1 && line[end + 1].Link == marked)
                {
                    end++;
                }

                return new TerminalLink(address, row, start, row, end);
            }

            return FindWritten(buffer, row, column);
        }
    }

    private static TerminalLink? FindWritten(TerminalScreenBuffer buffer, int row, int column)
    {
        int first = row;
        while (first > 0 && row - first < MaxRows && IsWrapped(buffer.GetLineUnsafe(first - 1)))
        {
            first--;
        }

        // One character per cell, so a place in the text is a cell.
        var text = new StringBuilder();
        var cells = new List<(int Row, int Column)>();
        for (int r = first; r - row < MaxRows; r++)
        {
            TerminalCell[] line = buffer.GetLineUnsafe(r);
            for (int c = 0; c < line.Length; c++)
            {
                text.Append(line[c].Rune is > ' ' and < 0x10000 and var rune ? (char)rune : ' ');
                cells.Add((r, c));
            }

            if (!IsWrapped(line))
            {
                break;
            }
        }

        int at = cells.IndexOf((row, column));
        foreach (Match match in WebAddress().Matches(text.ToString()))
        {
            string address = TrimEnd(match.Value);
            if (at >= match.Index && at < match.Index + address.Length && IsWebAddress(address))
            {
                (int endRow, int endColumn) = cells[match.Index + address.Length - 1];
                (int startRow, int startColumn) = cells[match.Index];
                return new TerminalLink(address, startRow, startColumn, endRow, endColumn);
            }
        }

        return null;
    }

    private static bool IsWrapped(TerminalCell[] line) => line.Length > 0 && (line[^1].Attributes & CellAttributes.Wrapped) != 0;

    /// <summary>Takes off the full stop of the sentence and a bracket that was opened before the address.</summary>
    private static string TrimEnd(string address)
    {
        while (address.Length > 0)
        {
            char last = address[^1];
            if (".,;:!?*'".Contains(last) || last == ')' && address.Count(c => c == ')') > address.Count(c => c == '('))
            {
                address = address[..^1];
                continue;
            }

            break;
        }

        return address;
    }

    [GeneratedRegex(@"https?://[^\s""<>`|{}\[\]\\^\u2500-\u259F]+", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();
}
