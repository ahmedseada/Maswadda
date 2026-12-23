using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>Element-core payloads survive a real SQLite save and reload under their new item types.</summary>
[Trait("Category", "Infrastructure")]
public sealed class ElementCorePersistenceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaElementTests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp folder cleanup is best effort.
        }
    }

    [Fact]
    public async Task EveryNewElementPayloadRoundTripsThroughSqlite()
    {
        var colorPalette = new ColorPaletteElementCore();
        colorPalette.Add("#123456", "Deep");
        var decision = new DecisionMatrixElementCore();
        decision.SetScore(decision.Options[2].Id, decision.Criteria[0].Id, 10);
        var counter = new CounterElementCore(new CounterElementData { Mode = CounterMode.Progress, Value = 3, Target = 7 });
        var contact = new ContactElementCore(new ContactElementData { Name = "أحمد سعادة", Email = "a@b.co" });

        var cores = new Dictionary<CanvasItemType, IElementCore>
        {
            [CanvasItemType.DataViewer] = new DataViewerElementCore(new DataViewerElementData { Source = "a: [1, 2]", Format = DataFormat.Yaml }),
            [CanvasItemType.TextDiff] = TextDiffElementCore.FromTexts("L", "one\ntwo", "R", "one\nthree"),
            [CanvasItemType.ColorPalette] = colorPalette,
            [CanvasItemType.FlowShape] = FlowShapeElementCore.Create(FlowShapeKind.Database),
            [CanvasItemType.DecisionMatrix] = decision,
            [CanvasItemType.Counter] = counter,
            [CanvasItemType.QrCode] = QrCodeElementCore.FromLink("https://example.com"),
            [CanvasItemType.Contact] = contact
        };

        Guid boardId;
        var ids = new Dictionary<CanvasItemType, Guid>();
        await using (ServiceProvider sp = await BuildInitializedProviderAsync())
        {
            Board board = await sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync("Elements", null);
            boardId = board.Id;
            ICanvasItemRepository repo = sp.GetRequiredService<ICanvasItemRepository>();
            foreach ((CanvasItemType type, IElementCore core) in cores)
            {
                CanvasItem item = CanvasItem.Create(
                    boardId,
                    type,
                    type.ToString(),
                    CanvasRect.Create(0, 0, 300, 200),
                    StorageMode.Inline,
                    DateTimeOffset.UtcNow,
                    textContent: SaveCore(core));
                await repo.SaveAsync(item);
                ids[type] = item.Id;
            }
        }

        SqliteConnection.ClearAllPools();

        await using (ServiceProvider sp = await BuildInitializedProviderAsync())
        {
            BoardSnapshot? snapshot = await sp.GetRequiredService<BoardWorkspaceService>().LoadBoardAsync(boardId);
            Assert.NotNull(snapshot);
            foreach ((CanvasItemType type, IElementCore original) in cores)
            {
                CanvasItem reloaded = Assert.Single(snapshot.Items, i => i.Id == ids[type]);
                Assert.Equal(type, reloaded.ItemType);
                IElementCore restored = LoadCore(type, reloaded.TextContent);
                Assert.Equal(original.ToPlainText(), restored.ToPlainText());
                Assert.Equal(original.ToMarkdown(type.ToString()), restored.ToMarkdown(type.ToString()));
            }
        }
    }

    private static string SaveCore(IElementCore core) => core switch
    {
        DataViewerElementCore c => c.Save(),
        TextDiffElementCore c => c.Save(),
        ColorPaletteElementCore c => c.Save(),
        FlowShapeElementCore c => c.Save(),
        DecisionMatrixElementCore c => c.Save(),
        CounterElementCore c => c.Save(),
        QrCodeElementCore c => c.Save(),
        ContactElementCore c => c.Save(),
        _ => throw new ArgumentOutOfRangeException(nameof(core))
    };

    private static IElementCore LoadCore(CanvasItemType type, string? json) => type switch
    {
        CanvasItemType.DataViewer => DataViewerElementCore.Load(json),
        CanvasItemType.TextDiff => TextDiffElementCore.Load(json),
        CanvasItemType.ColorPalette => ColorPaletteElementCore.Load(json),
        CanvasItemType.FlowShape => FlowShapeElementCore.Load(json),
        CanvasItemType.DecisionMatrix => DecisionMatrixElementCore.Load(json),
        CanvasItemType.Counter => CounterElementCore.Load(json),
        CanvasItemType.QrCode => QrCodeElementCore.Load(json),
        CanvasItemType.Contact => ContactElementCore.Load(json),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private async Task<ServiceProvider> BuildInitializedProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = _tempRoot });
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }
}
