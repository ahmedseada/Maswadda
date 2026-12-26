using System.Text.Json;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Elements;

/// <summary>Reads what Frame, Flow Shape and Decision Matrix cards stored, for the card they become. Nothing written in them is lost.</summary>
internal static class RetiredCards
{
    /// <summary>The text a frame or a flow shape had: the description or the label. Older cards stored it plain.</summary>
    public static string? NoteText(CanvasItemType type, string? stored) =>
        Read<Written>(stored) is { } data ? type == CanvasItemType.Frame ? data.Description : data.Text : stored;

    public static string? FrameTint(string? stored) => Read<Written>(stored)?.FillColor;

    /// <summary>
    /// A frame lay behind its cards, so its note is small and stands where the frame's header was, with its lower edge above the first
    /// cards. It grows upwards with its text.
    /// </summary>
    public static CanvasRect NoteBounds(CanvasRect frame, string? text)
    {
        const double header = 44;
        double lines = Math.Ceiling((text?.Length ?? 0) / 45.0) + (text?.Count(c => c == '\n') ?? 0);
        double height = Math.Min(84 + (Math.Max(0, lines - 1) * 20), 260);
        return CanvasRect.Create(frame.X, frame.Y + header - height, Math.Min(frame.Width, 420), height);
    }

    /// <summary>The matrix as a table: an option per row, its scores, and the weighted total it had.</summary>
    public static string? MatrixTable(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        if (Read<Matrix>(stored) is not { } matrix)
        {
            return new TableElementCore(new TableElementData { HasHeaderRow = false, Cells = [[stored]] }).Save();
        }

        List<Criterion> criteria = matrix.Criteria ?? [];
        List<List<string>> cells = [["Option", .. criteria.Select(c => $"{c.Name} ×{InvariantNumber.Format(c.Weight)}"), "Total"]];
        foreach (Option option in matrix.Options ?? [])
        {
            List<decimal> scores = [.. criteria.Select(c => option.Scores?.GetValueOrDefault(c.Id ?? string.Empty) ?? 0)];
            cells.Add([option.Name ?? string.Empty, .. scores.Select(s => InvariantNumber.Format(s)), InvariantNumber.Format(criteria.Zip(scores, (c, s) => c.Weight * s).Sum())]);
        }

        return new TableElementCore(new TableElementData { HasHeaderRow = true, Cells = cells }).Save();
    }

    private static T? Read<T>(string? stored)
        where T : class
    {
        try
        {
            return stored?.TrimStart().StartsWith('{') == true ? ElementJson.Deserialize<T>(stored) : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null; // damaged: the card shows what is stored
        }
    }

    private sealed record Written(string? Description, string? FillColor, string? Text);

    private sealed record Matrix(List<Criterion>? Criteria, List<Option>? Options);

    private sealed record Criterion(string? Id, string? Name, decimal Weight = 1);

    private sealed record Option(string? Name, Dictionary<string, decimal>? Scores);
}
