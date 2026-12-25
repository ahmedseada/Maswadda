using System.Text;
using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;

namespace Maswadda.Tests.Elements.Conversion;

/// <summary>Reversible test protector (never use outside tests).</summary>
internal sealed class TestSecretProtector : ISecretProtector
{
    public string Scheme => "test-v1";

    public string Protect(string plaintext) => Convert.ToBase64String(Encoding.UTF8.GetBytes(new string(plaintext.Reverse().ToArray())));

    public string Unprotect(string protectedValue) => new(Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue)).Reverse().ToArray());
}

/// <summary>Builds the conversion service and sample cards of every type.</summary>
internal sealed class ConversionTestKit
{
    public ConversionTestKit(bool withProtector = true)
    {
        Clock = new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        Protector = withProtector ? new TestSecretProtector() : null;
        Registry = ElementConversionRegistry.CreateDefault();
        Service = new ElementConversionService(Registry, Clock, Protector);
        Context = new ElementConversionContext(Clock, Protector);
    }

    public Guid BoardId { get; } = Guid.NewGuid();

    public FakeDateTimeProvider Clock { get; }

    public TestSecretProtector? Protector { get; }

    public ElementConversionRegistry Registry { get; }

    public ElementConversionService Service { get; }

    public ElementConversionContext Context { get; }

    public CanvasItem Card(
        CanvasItemType type,
        string? text,
        string title = "Card",
        string? language = null,
        double x = 0,
        double y = 0,
        double width = 280,
        double height = 170,
        string? marker = null,
        bool isTask = false,
        bool isDone = false) =>
        CanvasItem.Create(BoardId, type, title, CanvasRect.Create(x, y, width, height), StorageMode.Inline, Clock.UtcNow,
            textContent: text, codeLanguage: language, bulletMarkerStyle: marker, isTask: isTask, isTaskDone: isDone,
            backgroundColor: "#FEF3C7", borderColor: "#3B82F6");

    public IElementContentAdapter Adapter(CanvasItemType type) => Registry.Find(type)!;

    /// <summary>Converts content into a card of <paramref name="type"/> (throws when refused).</summary>
    public CanvasItem Make(CanvasItemType type, ElementContent content, out IReadOnlyList<string> losses)
    {
        ContentImportResult result = Adapter(type).FromContent(content, Context);
        Xunit.Assert.True(result.IsAccepted, $"{type} refused: {result.Rejection}");
        losses = result.Losses;
        return CanvasItem.Create(BoardId, type, "Made", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, Clock.UtcNow,
            textContent: result.Data!.TextContent, codeLanguage: result.Data.CodeLanguage, bulletMarkerStyle: result.Data.BulletMarkerStyle);
    }

    /// <summary>Converts a card to <paramref name="type"/> through neutral content.</summary>
    public CanvasItem Convert(CanvasItem card, CanvasItemType type, out IReadOnlyList<string> losses) =>
        Make(type, Service.ReadContent(card), out losses);

    /// <summary>One representative card of every registered type.</summary>
    public IReadOnlyList<CanvasItem> Samples()
    {
        var secret = new SecretElementCore();
        secret.SetLabel("API key");
        secret.SetValue("hunter2-top-secret", Protector ?? new TestSecretProtector());
        var table = new TableElementCore(new TableElementData { HasHeaderRow = true, Cells = [["Fruit", "Qty"], ["Apple", "3"], ["Pear", "5"]] });
        var contact = new ContactElementCore(new ContactElementData { Name = "Ann Lee", Email = "ann@example.com", Phone = "+1 555 0100", Company = "Acme" });
        var counter = new CounterElementCore(new CounterElementData { Value = 12, Unit = "km" });
        var frame = new FrameElementCore(FrameElementCore.FromLegacySectionText("Sprint plan\n- design\n- build"));
        return
        [
            Card(CanvasItemType.Text, "Groceries\n  milk\n  eggs\nWork\n  fix bug", "Note"),
            Card(CanvasItemType.Code, "public sealed class Point\n{\n    public int X { get; set; }\n}", "Point", "csharp"),
            Card(CanvasItemType.BulletList, "alpha\n  beta\ngamma", "Bullets"),
            Card(CanvasItemType.TaskList, "[x] write spec\n[ ] review", "Tasks"),
            Card(CanvasItemType.TreeView, "root\n  child\n    leaf\n  sibling", "Tree"),
            Card(CanvasItemType.Table, table.Save(), "Fruit"),
            Card(CanvasItemType.Link, "https://example.com/docs", "Example docs"),
            Card(CanvasItemType.QrCode, QrCodeElementCore.FromLink("https://example.com").Save(), "QR"),
            Card(CanvasItemType.Mermaid, new MermaidElementCore().Save(), "Flow"),
            Card(CanvasItemType.Latex, new LatexElementCore().Save(), "Euler"),
            Card(CanvasItemType.DataViewer, new DataViewerElementCore().Save(), "Settings"),
            Card(CanvasItemType.TextDiff, new TextDiffElementCore().Save(), "Diff"),
            Card(CanvasItemType.DecisionMatrix, new DecisionMatrixElementCore().Save(), "Choice"),
            Card(CanvasItemType.Frame, frame.Save(), "Sprint"),
            Card(CanvasItemType.FlowShape, FlowShapeElementCore.Create(FlowShapeKind.Process).Save(), "Step"),
            Card(CanvasItemType.Reminder, ReminderElementCore.CreateNew("Call mom", Clock, TimeZoneInfo.Utc).Save(), "Reminder"),
            Card(CanvasItemType.Calendar, new CalendarElementCore(new CalendarElementData { Events = [new() { Title = "Review", StartUtc = Clock.UtcNow, DurationMinutes = 30 }] }).Save(), "Calendar"),
            Card(CanvasItemType.Agenda, new CalendarElementCore(new CalendarElementData { Events = [new() { Title = "Trip", Day = new DateOnly(2026, 12, 30) }] }).Save(), "Agenda"),
            Card(CanvasItemType.Timer, new TimerElementCore(null, Clock).Save(), "Focus"),
            Card(CanvasItemType.Counter, counter.Save(), "Distance"),
            Card(CanvasItemType.ColorPalette, new ColorPaletteElementCore().Save(), "Palette"),
            Card(CanvasItemType.Contact, contact.Save(), "Ann"),
            Card(CanvasItemType.Secret, secret.Save(), "Secret"),
            Card(CanvasItemType.Ink, new InkElementCore().Save(), "Sketch"),
            Card(CanvasItemType.Image, "a caption", "Photo")
        ];
    }
}
