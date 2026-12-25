using System.Text;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Elements.Conversion;

/// <summary>Converts a sample card of every type to every type and prints the ✔ / ◐ / ✖ matrix.</summary>
[Trait("Category", "Conversion")]
public sealed class ConversionMatrixTests(ITestOutputHelper output)
{
    [Fact]
    public void EveryPair_EvaluatesWithoutThrowing_AndPrintsTheMatrix()
    {
        var kit = new ConversionTestKit();
        IReadOnlyList<CanvasItem> samples = kit.Samples();
        List<IElementContentAdapter> columns = kit.Registry.Adapters.Where(a => samples.Any(s => s.ItemType == a.Type)).ToList();
        var sb = new StringBuilder();
        sb.Append("from \\ to".PadRight(14));
        foreach (IElementContentAdapter column in columns)
        {
            sb.Append(Short(column.Type).PadRight(5));
        }

        sb.AppendLine();
        foreach (CanvasItem sample in samples)
        {
            sb.Append(Short(sample.ItemType).PadRight(14));
            foreach (IElementContentAdapter column in columns)
            {
                string mark;
                if (column.Type == sample.ItemType)
                {
                    mark = "·";
                }
                else
                {
                    ConversionOption option = kit.Service.EvaluateConvert([sample], column.Type);
                    mark = option.Fidelity switch
                    {
                        ConversionFidelity.Lossless => "✔",
                        ConversionFidelity.Lossy => "◐",
                        _ => "✖"
                    };
                }

                sb.Append(mark.PadRight(5));
            }

            sb.AppendLine();
        }

        string matrix = sb.ToString();
        output.WriteLine(matrix);
        string? dump = Environment.GetEnvironmentVariable("MASWADDA_CONVERSION_MATRIX");
        if (!string.IsNullOrWhiteSpace(dump))
        {
            File.WriteAllText(dump, matrix, Encoding.UTF8);
        }

        Assert.Contains("✔", matrix, StringComparison.Ordinal);
        Assert.Contains("◐", matrix, StringComparison.Ordinal);
    }

    private static string Short(CanvasItemType type) => type switch
    {
        CanvasItemType.Text => "Note",
        CanvasItemType.Code => "Code",
        CanvasItemType.BulletList => "Bul",
        CanvasItemType.TaskList => "Task",
        CanvasItemType.TreeView => "Tree",
        CanvasItemType.Table => "Tbl",
        CanvasItemType.Link => "Link",
        CanvasItemType.QrCode => "QR",
        CanvasItemType.Mermaid => "Mmd",
        CanvasItemType.Latex => "TeX",
        CanvasItemType.DataViewer => "Data",
        CanvasItemType.TextDiff => "Diff",
        CanvasItemType.DecisionMatrix => "DM",
        CanvasItemType.Frame => "Frm",
        CanvasItemType.FlowShape => "Flow",
        CanvasItemType.Reminder => "Rem",
        CanvasItemType.Calendar => "Cal",
        CanvasItemType.Agenda => "Agd",
        CanvasItemType.Timer => "Tmr",
        CanvasItemType.Counter => "Cnt",
        CanvasItemType.ColorPalette => "Pal",
        CanvasItemType.Contact => "Cont",
        CanvasItemType.Secret => "Sec",
        CanvasItemType.Ink => "Ink",
        CanvasItemType.Image => "Img",
        _ => type.ToString()
    };
}
