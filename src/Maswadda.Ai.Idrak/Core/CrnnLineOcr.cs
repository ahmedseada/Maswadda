using System.Text;
using Idrak.Abstraction.Data;
using Idrak.Abstraction.Generation;
using Idrak.Vision;
using Idrak.Vision.Abstractions;
using Idrak.Vision.Plugins.Crnn;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak;

/// <summary>A text line's box on the page and what the recognizer read in it.</summary>
public sealed record OcrLineReading(int Index, int X, int Y, int Width, int Height, string Text, double Confidence);

/// <summary>
/// Turns recognized lines into the overlay's lines and the page's text: empty readings dropped, whitespace collapsed, lines
/// ordered top to bottom, and pieces on the same row (vertical overlap of at least half the shorter line) joined in reading
/// order: left to right, or right to left for an Arabic row.
/// </summary>
public static class OcrLineAssembler
{
    public static IReadOnlyList<DetectedOcrLine> Assemble(IReadOnlyList<OcrLineReading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        return
        [
            .. readings
                .Select(r => r with { Text = Normalize(r.Text) })
                .Where(r => r.Text.Length > 0)
                .OrderBy(r => r.Y)
                .ThenBy(r => r.X)
                .Select(r => new DetectedOcrLine(r.Index, r.X, r.Y, r.Width, r.Height, r.Text, r.Confidence, ScriptDriftGuard.IsPrimarilyArabic(r.Text)))
        ];
    }

    /// <summary>The page's text: one line per row, a row's pieces joined in its reading direction.</summary>
    public static string FullText(IReadOnlyList<DetectedOcrLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var rows = new List<List<DetectedOcrLine>>();
        foreach (DetectedOcrLine line in lines.OrderBy(l => l.Y))
        {
            List<DetectedOcrLine>? row = rows.LastOrDefault();
            if (row is not null && row.Any(other => SameRow(other, line)))
            {
                row.Add(line);
            }
            else
            {
                rows.Add([line]);
            }
        }

        var text = new StringBuilder();
        foreach (List<DetectedOcrLine> row in rows)
        {
            bool rtl = row.Count(l => l.IsRightToLeft) * 2 > row.Count;
            IEnumerable<DetectedOcrLine> ordered = rtl ? row.OrderByDescending(l => l.X + l.Width) : row.OrderBy(l => l.X);
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(string.Join(' ', ordered.Select(l => l.Text)));
        }

        return text.ToString();
    }

    private static bool SameRow(DetectedOcrLine a, DetectedOcrLine b)
    {
        int overlap = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return overlap * 2 >= Math.Min(a.Height, b.Height);
    }

    private static string Normalize(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>
/// Tiny OCR (L2.04, image OCR): Idrak's projection line segmenter finds the text lines, the CRNN line recognizer (e.g. the
/// 3 MB Qari crnn-v3.1, Arabic and Latin) reads them, and <see cref="OcrLineAssembler"/> orders them.
/// </summary>
public static class CrnnLineOcr
{
    /// <summary>The page's text lines (deskewed up to 5°).</summary>
    public static PageLines Segment(ImageData page) =>
        TextLineSegmenters.Segment(page, new LineSegmentationOptions { MaxSkew = 5.0, SkewStep = 0.25 }, TextLineSegmenters.Projection);

    /// <summary>Reads every line of <paramref name="lines"/> with <paramref name="recognizer"/>.</summary>
    public static IReadOnlyList<DetectedOcrLine> Read(CrnnRecognizer recognizer, PageLines lines)
    {
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Lines.Count == 0)
        {
            return [];
        }

        IReadOnlyList<RecognizedLine> read = recognizer.Read(
            [.. lines.Lines.Select(l => l.Image)],
            "greedy",
            new CtcDecodeOptions(),
            new MeasuredLineBatches(recognizer.Device));
        return OcrLineAssembler.Assemble(
        [
            .. lines.Lines.Select((l, i) => new OcrLineReading(l.Index, l.X, l.Y, l.Width, l.Height, read[i].Text, read[i].Confidence))
        ]);
    }
}
