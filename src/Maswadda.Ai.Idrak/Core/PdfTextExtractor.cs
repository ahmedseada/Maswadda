using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// A small native PDF text-layer reader: literal "(…)" and hex "&lt;…&gt;" strings in Tj/TJ/'/" operators, decoded through
/// each font's ToUnicode CMap (bfchar and bfrange, 1- or 2-byte codes, as Chrome, Edge and Word write CID fonts), with
/// FlateDecode streams and compressed object streams (/ObjStm). Arabic presentation forms are folded to base letters.
/// Scanned PDFs (pages that are only images) have no text layer and yield an empty string.
/// </summary>
public static partial class PdfTextExtractor
{
    private sealed class CMap
    {
        public int CodeBytes { get; set; } = 1;
        public Dictionary<int, string> Map { get; } = [];
    }

    public static string Extract(byte[] pdf, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        if (pdf.Length < 8)
        {
            return string.Empty;
        }

        string raw = Encoding.Latin1.GetString(pdf);
        Dictionary<int, string> objects = ReadObjects(pdf, raw, out List<string> contentStreams);
        Dictionary<int, CMap> cmapsByFont = ReadFontCMaps(objects);
        Dictionary<string, List<int>> fontsByName = ReadFontNames(objects);

        var output = new StringBuilder();
        foreach (string content in contentStreams)
        {
            ct.ThrowIfCancellationRequested();
            if (content.Contains("BT", StringComparison.Ordinal))
            {
                ReadContent(content, cmapsByFont, fontsByName, output);
            }
        }

        string text = output.ToString().Normalize(NormalizationForm.FormKC);
        return string.Join('\n', text.Split('\n').Select(l => ToLogicalOrder(l.TrimEnd())).Where(l => l.Length > 0)).Trim();
    }

    // Every "N G obj … endobj" (dictionary text, with its stream decoded) and the objects inside object streams; also
    // returns every decoded stream, the candidates for page content.
    private static Dictionary<int, string> ReadObjects(byte[] pdf, string raw, out List<string> streams)
    {
        var objects = new Dictionary<int, string>();
        streams = [];
        foreach (Match m in ObjectRegex().Matches(raw))
        {
            int number = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            string body = m.Groups["body"].Value;
            Match stream = StreamRegex().Match(body);
            if (!stream.Success)
            {
                objects[number] = body;
                continue;
            }

            string dict = body[..stream.Index];
            int start = m.Groups["body"].Index + stream.Groups["data"].Index;
            int length = stream.Groups["data"].Length;
            string data = DecodeStream(pdf, start, length, dict);
            objects[number] = dict + "\nstream\n" + data;
            streams.Add(data);
            if (dict.Contains("/ObjStm", StringComparison.Ordinal))
            {
                foreach ((int inner, string innerBody) in ReadObjectStream(dict, data))
                {
                    objects.TryAdd(inner, innerBody);
                }
            }
        }

        return objects;
    }

    private static IEnumerable<(int Number, string Body)> ReadObjectStream(string dict, string data)
    {
        int n = IntValue(dict, "/N");
        int first = IntValue(dict, "/First");
        if (n <= 0 || first <= 0 || first > data.Length)
        {
            yield break;
        }

        string[] header = data[..first].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var entries = new List<(int Number, int Offset)>();
        for (int i = 0; i + 1 < header.Length && entries.Count < n; i += 2)
        {
            if (int.TryParse(header[i], out int number) && int.TryParse(header[i + 1], out int offset))
            {
                entries.Add((number, offset));
            }
        }

        for (int i = 0; i < entries.Count; i++)
        {
            int begin = first + entries[i].Offset;
            int end = i + 1 < entries.Count ? first + entries[i + 1].Offset : data.Length;
            if (begin >= 0 && begin < end && end <= data.Length)
            {
                yield return (entries[i].Number, data[begin..end]);
            }
        }
    }

    private static Dictionary<int, CMap> ReadFontCMaps(Dictionary<int, string> objects)
    {
        var result = new Dictionary<int, CMap>();
        foreach ((int number, string body) in objects)
        {
            Match toUnicode = ToUnicodeRegex().Match(body);
            if (toUnicode.Success
                && objects.TryGetValue(int.Parse(toUnicode.Groups["ref"].Value, CultureInfo.InvariantCulture), out string? cmapObject)
                && cmapObject.Contains("begincmap", StringComparison.Ordinal))
            {
                result[number] = ParseCMap(cmapObject);
            }
        }

        return result;
    }

    // Resource names (/F1) to font objects, from every /Font << /F1 5 0 R … >> dictionary (inline or referenced).
    private static Dictionary<string, List<int>> ReadFontNames(Dictionary<int, string> objects)
    {
        var names = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        void AddEntries(string fontDict)
        {
            foreach (Match entry in NameRefRegex().Matches(fontDict))
            {
                string name = entry.Groups["name"].Value;
                int font = int.Parse(entry.Groups["ref"].Value, CultureInfo.InvariantCulture);
                if (!names.TryGetValue(name, out List<int>? list))
                {
                    names[name] = list = [];
                }

                if (!list.Contains(font))
                {
                    list.Add(font);
                }
            }
        }

        foreach (string body in objects.Values)
        {
            foreach (Match inline in FontDictRegex().Matches(body))
            {
                AddEntries(inline.Groups["dict"].Value);
            }

            foreach (Match reference in FontRefRegex().Matches(body))
            {
                if (objects.TryGetValue(int.Parse(reference.Groups["ref"].Value, CultureInfo.InvariantCulture), out string? fontDict))
                {
                    AddEntries(fontDict);
                }
            }
        }

        return names;
    }

    private static CMap ParseCMap(string text)
    {
        var cmap = new CMap();
        Match space = CodespaceRegex().Match(text);
        if (space.Success)
        {
            cmap.CodeBytes = Math.Max(1, space.Groups["lo"].Value.Length / 2);
        }

        foreach (Match block in BfCharBlockRegex().Matches(text))
        {
            foreach (Match pair in HexPairRegex().Matches(block.Groups["body"].Value))
            {
                cmap.Map[HexToInt(pair.Groups["a"].Value)] = HexToUtf16(pair.Groups["b"].Value);
            }
        }

        foreach (Match block in BfRangeBlockRegex().Matches(text))
        {
            foreach (Match range in RangeRegex().Matches(block.Groups["body"].Value))
            {
                int lo = HexToInt(range.Groups["lo"].Value);
                int hi = HexToInt(range.Groups["hi"].Value);
                if (hi < lo || hi - lo > 65535)
                {
                    continue;
                }

                if (range.Groups["array"].Success)
                {
                    MatchCollection items = HexItemRegex().Matches(range.Groups["array"].Value);
                    for (int i = 0; i < items.Count && lo + i <= hi; i++)
                    {
                        cmap.Map[lo + i] = HexToUtf16(items[i].Groups["h"].Value);
                    }
                }
                else
                {
                    string start = HexToUtf16(range.Groups["dst"].Value);
                    if (start.Length == 0)
                    {
                        continue;
                    }

                    for (int code = lo; code <= hi; code++)
                    {
                        char last = (char)(start[^1] + (code - lo));
                        cmap.Map[code] = start[..^1] + last;
                    }
                }
            }
        }

        return cmap;
    }

    private static void ReadContent(string content, Dictionary<int, CMap> cmapsByFont, Dictionary<string, List<int>> fontsByName, StringBuilder output)
    {
        var operands = new List<object>();
        List<CMap> fontCMaps = [];
        int i = 0;
        int lineStart = output.Length;
        while (i < content.Length)
        {
            char c = content[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '%')
            {
                while (i < content.Length && content[i] is not ('\n' or '\r'))
                {
                    i++;
                }
            }
            else if (c == '(')
            {
                operands.Add(ReadLiteral(content, ref i));
            }
            else if (c == '<' && i + 1 < content.Length && content[i + 1] == '<')
            {
                int close = content.IndexOf(">>", i + 2, StringComparison.Ordinal);
                i = close < 0 ? content.Length : close + 2;
            }
            else if (c == '<')
            {
                operands.Add(ReadHex(content, ref i));
            }
            else if (c == '[')
            {
                operands.Add(ReadArray(content, ref i));
            }
            else if (c == '/')
            {
                int start = ++i;
                while (i < content.Length && !char.IsWhiteSpace(content[i]) && content[i] is not ('/' or '[' or '(' or '<' or ']'))
                {
                    i++;
                }

                operands.Add(new PdfName(content[start..i]));
            }
            else if (char.IsDigit(c) || c is '-' or '+' or '.')
            {
                int start = i++;
                while (i < content.Length && (char.IsDigit(content[i]) || content[i] == '.'))
                {
                    i++;
                }

                operands.Add(double.TryParse(content[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0d);
            }
            else
            {
                int start = i;
                while (i < content.Length && !char.IsWhiteSpace(content[i]) && content[i] is not ('/' or '[' or '(' or '<'))
                {
                    i++;
                }

                if (i == start)
                {
                    i++;
                    continue;
                }

                string op = content[start..i];
                switch (op)
                {
                    case "Tf" when operands.Count >= 2 && operands[^2] is PdfName font:
                        fontCMaps = fontsByName.TryGetValue(font.Value, out List<int>? fonts)
                            ? [.. fonts.Where(cmapsByFont.ContainsKey).Select(f => cmapsByFont[f])]
                            : [];
                        break;
                    case "Tj" or "'" or "\"" when operands.Count > 0 && operands[^1] is byte[] bytes:
                        if (op != "Tj")
                        {
                            NewLine(output, ref lineStart);
                        }

                        output.Append(DecodeString(bytes, fontCMaps));
                        break;
                    case "TJ" when operands.Count > 0 && operands[^1] is List<object> array:
                        foreach (object item in array)
                        {
                            if (item is byte[] piece)
                            {
                                output.Append(DecodeString(piece, fontCMaps));
                            }
                            else if (item is double kern && kern < -200 && output.Length > lineStart && output[^1] != ' ')
                            {
                                output.Append(' ');
                            }
                        }

                        break;
                    case "T*":
                    case "Td" or "TD" when operands.Count >= 2 && operands[^1] is double ty && Math.Abs(ty) > 0.01:
                    case "Tm" or "ET":
                        NewLine(output, ref lineStart);
                        break;
                }

                operands.Clear();
            }
        }

        NewLine(output, ref lineStart);
    }

    /// <summary>
    /// Arabic written in visual order (Chrome and Edge draw right-to-left runs glyph by glyph from the left, so the text
    /// layer reads backwards) put back in reading order. A line is taken as visual when more of its Arabic words end in
    /// "لا" (a reversed "ال" article) than start with "ال"; the line is reversed and its Latin/digit runs are turned back.
    /// </summary>
    public static string ToLogicalOrder(string line)
    {
        if (string.IsNullOrEmpty(line) || !line.Any(c => c is >= '\u0600' and <= '\u06FF'))
        {
            return line;
        }

        string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string([.. w.Where(c => c is >= '\u0600' and <= '\u06FF')]))
            .Where(w => w.Length > 2)
            .ToArray();
        int logical = words.Count(w => w.StartsWith("ال", StringComparison.Ordinal));
        int visual = words.Count(w => w.EndsWith("لا", StringComparison.Ordinal));
        if (visual <= logical)
        {
            return line;
        }

        char[] reversed = line.ToCharArray();
        Array.Reverse(reversed);
        string flipped = new(reversed);
        return LatinRunRegex().Replace(flipped, m =>
        {
            char[] run = m.Value.ToCharArray();
            Array.Reverse(run);
            return new string(run);
        });
    }

    private static void NewLine(StringBuilder output, ref int lineStart)
    {
        if (output.Length > lineStart)
        {
            output.Append('\n');
        }

        lineStart = output.Length;
    }

    private static string DecodeString(byte[] bytes, List<CMap> candidates)
    {
        if (candidates.Count > 0)
        {
            // Several fonts can share a resource name across pages: use the CMap that maps the most of this string's codes.
            (CMap? best, int hits) = (null, -1);
            foreach (CMap cmap in candidates)
            {
                int count = Codes(bytes, cmap.CodeBytes).Count(cmap.Map.ContainsKey);
                if (count > hits)
                {
                    (best, hits) = (cmap, count);
                }
            }

            if (best is not null && hits > 0)
            {
                var sb = new StringBuilder();
                foreach (int code in Codes(bytes, best.CodeBytes))
                {
                    if (best.Map.TryGetValue(code, out string? mapped))
                    {
                        sb.Append(mapped);
                    }
                }

                return sb.ToString();
            }
        }

        var text = new StringBuilder(bytes.Length);
        foreach (byte b in bytes)
        {
            char ch = (char)b;
            if (!char.IsControl(ch) || ch is '\t')
            {
                text.Append(ch);
            }
        }

        return text.ToString();
    }

    private static IEnumerable<int> Codes(byte[] bytes, int codeBytes)
    {
        for (int i = 0; i + codeBytes <= bytes.Length; i += codeBytes)
        {
            yield return codeBytes == 2 ? (bytes[i] << 8) | bytes[i + 1] : bytes[i];
        }
    }

    private static byte[] ReadLiteral(string s, ref int i)
    {
        var bytes = new List<byte>();
        int depth = 0;
        i++;
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '\\' && i < s.Length)
            {
                char next = s[i++];
                switch (next)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add(8); break;
                    case 'f': bytes.Add(12); break;
                    case '\r' or '\n': break;
                    default:
                        if (next is >= '0' and <= '7')
                        {
                            int octal = next - '0';
                            for (int k = 0; k < 2 && i < s.Length && s[i] is >= '0' and <= '7'; k++)
                            {
                                octal = (octal * 8) + (s[i++] - '0');
                            }

                            bytes.Add((byte)octal);
                        }
                        else
                        {
                            bytes.Add((byte)next);
                        }

                        break;
                }
            }
            else if (c == '(')
            {
                depth++;
                bytes.Add((byte)c);
            }
            else if (c == ')')
            {
                if (depth-- == 0)
                {
                    break;
                }

                bytes.Add((byte)c);
            }
            else
            {
                bytes.Add((byte)c);
            }
        }

        return [.. bytes];
    }

    private static byte[] ReadHex(string s, ref int i)
    {
        int close = s.IndexOf('>', i + 1);
        string hex = close < 0 ? s[(i + 1)..] : s[(i + 1)..close];
        i = close < 0 ? s.Length : close + 1;
        string digits = new([.. hex.Where(Uri.IsHexDigit)]);
        if (digits.Length % 2 == 1)
        {
            digits += "0";
        }

        return Convert.FromHexString(digits);
    }

    private static List<object> ReadArray(string s, ref int i)
    {
        var items = new List<object>();
        i++;
        while (i < s.Length && s[i] != ']')
        {
            char c = s[i];
            if (c == '(')
            {
                items.Add(ReadLiteral(s, ref i));
            }
            else if (c == '<')
            {
                items.Add(ReadHex(s, ref i));
            }
            else if (char.IsDigit(c) || c is '-' or '+' or '.')
            {
                int start = i++;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.'))
                {
                    i++;
                }

                items.Add(double.TryParse(s[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0d);
            }
            else
            {
                i++;
            }
        }

        i++;
        return items;
    }

    private static string DecodeStream(byte[] pdf, int start, int length, string dict)
    {
        if (!dict.Contains("/FlateDecode", StringComparison.Ordinal))
        {
            return Encoding.Latin1.GetString(pdf, start, length);
        }

        foreach (bool zlib in new[] { true, false })
        {
            try
            {
                using var ms = new MemoryStream(pdf, start, length, writable: false);
                using Stream inflate = zlib ? new ZLibStream(ms, CompressionMode.Decompress) : new DeflateStream(ms, CompressionMode.Decompress);
                using var reader = new StreamReader(inflate, Encoding.Latin1);
                return reader.ReadToEnd();
            }
            catch (InvalidDataException)
            {
                // try the other wrapper
            }
        }

        return string.Empty;
    }

    private static int IntValue(string dict, string key)
    {
        Match m = Regex.Match(dict, Regex.Escape(key) + @"\s+(\d+)");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    private static int HexToInt(string hex) => hex.Length == 0 ? 0 : int.Parse(hex.Length > 8 ? hex[^8..] : hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static string HexToUtf16(string hex)
    {
        string digits = new([.. hex.Where(Uri.IsHexDigit)]);
        if (digits.Length % 4 != 0)
        {
            digits = digits.PadLeft((digits.Length + 3) / 4 * 4, '0');
        }

        return Encoding.BigEndianUnicode.GetString(Convert.FromHexString(digits));
    }

    private sealed record PdfName(string Value);

    [GeneratedRegex(@"(?<n>\d+)\s+\d+\s+obj\b(?<body>[\s\S]*?)\bendobj")]
    private static partial Regex ObjectRegex();

    [GeneratedRegex(@"stream\r?\n(?<data>[\s\S]*?)\r?\n?endstream")]
    private static partial Regex StreamRegex();

    [GeneratedRegex(@"/ToUnicode\s+(?<ref>\d+)\s+\d+\s+R")]
    private static partial Regex ToUnicodeRegex();

    [GeneratedRegex(@"/Font\s*<<(?<dict>[\s\S]*?)>>")]
    private static partial Regex FontDictRegex();

    [GeneratedRegex(@"/Font\s+(?<ref>\d+)\s+\d+\s+R")]
    private static partial Regex FontRefRegex();

    [GeneratedRegex(@"/(?<name>[^\s/<>\[\]()]+)\s+(?<ref>\d+)\s+\d+\s+R")]
    private static partial Regex NameRefRegex();

    [GeneratedRegex(@"begincodespacerange\s*<(?<lo>[0-9A-Fa-f]+)>")]
    private static partial Regex CodespaceRegex();

    [GeneratedRegex(@"beginbfchar(?<body>[\s\S]*?)endbfchar")]
    private static partial Regex BfCharBlockRegex();

    [GeneratedRegex(@"beginbfrange(?<body>[\s\S]*?)endbfrange")]
    private static partial Regex BfRangeBlockRegex();

    [GeneratedRegex(@"<(?<a>[0-9A-Fa-f]+)>\s*<(?<b>[0-9A-Fa-f]*)>")]
    private static partial Regex HexPairRegex();

    [GeneratedRegex(@"<(?<lo>[0-9A-Fa-f]+)>\s*<(?<hi>[0-9A-Fa-f]+)>\s*(?:<(?<dst>[0-9A-Fa-f]*)>|\[(?<array>[^\]]*)\])")]
    private static partial Regex RangeRegex();

    [GeneratedRegex(@"<(?<h>[0-9A-Fa-f]*)>")]
    private static partial Regex HexItemRegex();

    [GeneratedRegex(@"[A-Za-z0-9][A-Za-z0-9.,:/\- ]*[A-Za-z0-9]|[A-Za-z0-9]")]
    private static partial Regex LatinRunRegex();
}
