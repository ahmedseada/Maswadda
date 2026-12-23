using System.Collections.ObjectModel;
using Maswadda.Application.Elements;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Elements;

/// <summary>
/// Shared base of row-based list elements (bullets, tasks): rows parsed from and serialized to
/// <see cref="CanvasItemViewModel.TextContent"/> one line per row, plus add/remove/commit commands.
/// Subclasses only define the line format, the new-row text and the markdown/plain renderings of a row.
/// </summary>
public abstract class StructuredListElementViewModel : CanvasItemViewModel
{
    private bool _syncingRows;

    protected StructuredListElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        AddRowCommand = new AsyncRelayCommand(() => AddRowAsync(NewRowText), onError: ex => Notifications.ReportCrash("Add Row", ex));
        RemoveRowCommand = new AsyncRelayCommand<StructuredListRowViewModel>(RemoveRowAsync, onError: ex => Notifications.ReportCrash("Remove Row", ex));
    }

    public ObservableCollection<StructuredListRowViewModel> Rows { get; } = [];

    public ICommand AddRowCommand { get; }

    /// <summary>Parameter: the row to remove.</summary>
    public ICommand RemoveRowCommand { get; }

    /// <summary>Text given to a row added with "+ Add".</summary>
    protected abstract string NewRowText { get; }

    /// <summary>Marker style for rows (bullet glyph, "Check" for tasks).</summary>
    protected abstract string RowMarkerStyle { get; }

    /// <summary>Parses one stored line into (text, checked); return null to skip the line.</summary>
    protected abstract (string Text, bool IsChecked)? ParseLine(string line, int lineCount);

    /// <summary>Formats one row as a stored line.</summary>
    protected abstract string FormatLine(StructuredListRowViewModel row);

    /// <summary>Markdown for one row (e.g. "- text", "1. text", "- [x] text").</summary>
    protected abstract string ToMarkdownLine(StructuredListRowViewModel row);

    /// <summary>Plain text for one row (default: marker and text).</summary>
    protected virtual string ToPlainLine(StructuredListRowViewModel row) => $"{row.DisplayMarker} {row.Text}";

    public void AddRow(string text)
    {
        Rows.Add(new StructuredListRowViewModel(text, false, Rows.Count, RowMarkerStyle));
        WriteElementData();
        OnRowsChanged();
    }

    public void RemoveRow(StructuredListRowViewModel row)
    {
        if (!Rows.Remove(row))
        {
            return;
        }

        for (int i = 0; i < Rows.Count; i++)
        {
            Rows[i].RowIndex = i;
        }

        WriteElementData();
        OnRowsChanged();
    }

    public override string ToPlainText() => string.Join('\n', Rows.Select(ToPlainLine));

    public override string ToMarkdown() => MarkdownBlocks.Heading(Title) + string.Join('\n', Rows.Select(ToMarkdownLine));

    /// <summary>Raised after rows were rebuilt, added, removed or committed (update summaries here).</summary>
    protected virtual void OnRowsChanged()
    {
    }

    protected override void LoadElementData() => RebuildRows();

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        if (!_syncingRows)
        {
            RebuildRows();
        }
    }

    protected override void WriteElementData()
    {
        _syncingRows = true;
        try
        {
            TextContent = string.Join('\n', Rows.Select(FormatLine));
        }
        finally
        {
            _syncingRows = false;
        }

        OnRowsChanged();
    }

    /// <summary>Strips a leading bullet glyph ("• ", "- ", "* ", "◦ ", "▪ ", "▸ ", "✓ ").</summary>
    protected static string StripLeadingBulletMarker(string line)
    {
        string trimmed = line.TrimStart();
        string[] markers = ["• ", "- ", "* ", "◦ ", "▪ ", "▸ ", "✓ "];
        return markers.Any(m => trimmed.StartsWith(m, StringComparison.Ordinal)) ? trimmed[2..] : trimmed;
    }

    private void RebuildRows()
    {
        Rows.Clear();
        string[] lines = (TextContent ?? string.Empty).Split('\n');
        foreach (string raw in lines)
        {
            if (ParseLine(raw.TrimEnd('\r'), lines.Length) is { } parsed)
            {
                Rows.Add(new StructuredListRowViewModel(parsed.Text, parsed.IsChecked, Rows.Count, RowMarkerStyle));
            }
        }

        OnRowsChanged();
    }

    private async Task AddRowAsync(string text)
    {
        AddRow(text);
        await CommitEditsAsync();
    }

    private async Task RemoveRowAsync(StructuredListRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        RemoveRow(row);
        await CommitEditsAsync();
    }
}
