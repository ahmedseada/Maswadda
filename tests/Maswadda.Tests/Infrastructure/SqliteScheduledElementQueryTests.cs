using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Infrastructure;

[Trait("Category", "Infrastructure")]
public sealed class SqliteScheduledElementQueryTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaScheduledTests_{Guid.NewGuid():N}");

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
            // Best effort: the OS temp folder is cleaned eventually.
        }
    }

    [Fact]
    public async Task ReturnsTimersAndRemindersFromEveryPad_AndNothingElse()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = _tempRoot });
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();

        BoardWorkspaceService workspace = provider.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository items = provider.GetRequiredService<ICanvasItemRepository>();
        Board padA = await workspace.CreateBoardAsync("A", null);
        Board padB = await workspace.CreateBoardAsync("B", null);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        CanvasItem timer = CanvasItem.Create(padA.Id, CanvasItemType.Timer, "Tea", CanvasRect.Create(0, 0, 260, 200), StorageMode.Inline, now, textContent: "{\"mode\":\"Countdown\"}");
        CanvasItem reminder = CanvasItem.Create(padB.Id, CanvasItemType.Reminder, "Call", CanvasRect.Create(0, 0, 260, 160), StorageMode.Inline, now);
        CanvasItem note = CanvasItem.Create(padA.Id, CanvasItemType.Text, "Note", CanvasRect.Create(0, 0, 260, 160), StorageMode.Inline, now, textContent: "hello");
        await items.SaveBatchAsync([timer, reminder, note]);

        SqliteScheduledElementQuery query = new(provider.GetRequiredService<SqliteConnectionFactory>());
        IReadOnlyList<ScheduledElementRecord> records = await query.GetScheduledElementsAsync();

        Assert.Equal(2, records.Count);
        ScheduledElementRecord t = Assert.Single(records, r => r.ItemType == CanvasItemType.Timer);
        Assert.Equal(timer.Id, t.ItemId);
        Assert.Equal(padA.Id, t.BoardId);
        Assert.Equal("Tea", t.Title);
        Assert.Equal("{\"mode\":\"Countdown\"}", t.TextContent);
        ScheduledElementRecord r = Assert.Single(records, x => x.ItemType == CanvasItemType.Reminder);
        Assert.Equal(padB.Id, r.BoardId);
        Assert.Null(r.TextContent);
    }
}
