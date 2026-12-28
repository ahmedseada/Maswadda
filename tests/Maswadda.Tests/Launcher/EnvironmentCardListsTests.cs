using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Launcher;

/// <summary>Environment cards of a database from before cards had their own lists.</summary>
public sealed class EnvironmentCardListsTests
{
    private const string AllServices = """{"environmentId":null}""";
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OldCards_GetTheServicesTheyHad_AndNothingAddedToAnotherCardShowsOnThem()
    {
        using var root = new TempFolder("MswEnvLists");
        Guid shared = Guid.NewGuid();
        CanvasItem old = null!, elsewhere = null!, own = null!, cleared = null!, chosen = null!, note = null!;
        string database;
        await using (ServiceProvider first = Services(root.Path))
        {
            await first.InitializeMaswaddaStorageAsync();
            database = first.GetRequiredService<MaswaddaStorageOptions>().DatabasePath;
            LauncherCatalog catalog = first.GetRequiredService<LauncherCatalog>();
            await catalog.AddAppsAsync([App("Api"), App("Web")], null);
            await catalog.AddAppsAsync([App("Web")], shared, newName: "Work"); // chosen by hand, so it takes nothing from an old card
            Guid list = Guid.NewGuid();
            await catalog.AddAppsAsync([App("Orders")], list, newName: "Environment");

            Board pad = Board.Create("Pad", null, Now), other = Board.Create("Other", null, Now);
            await first.GetRequiredService<IBoardRepository>().SaveAsync(pad);
            await first.GetRequiredService<IBoardRepository>().SaveAsync(other);
            old = Card(pad, "Environment", AllServices);
            elsewhere = Card(other, "بيئة", null);
            own = Card(pad, "Environment", Stored(c => c.SetOwn(list)));
            cleared = Card(pad, "Environment", Stored(c => c.SetOwn(null)));
            chosen = Card(pad, "Environment", Stored(c => c.SetEnvironment(shared)));
            note = CanvasItem.Create(pad.Id, CanvasItemType.Text, "Note", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, Now, AllServices);
            await first.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync([old, elsewhere, own, cleared, chosen, note]);
        }

        await ExecuteAsync(database, "DELETE FROM schema_migrations WHERE version = 331;");
        await using (ServiceProvider second = Services(root.Path))
        {
            await second.InitializeMaswaddaStorageAsync();
            LauncherCatalog catalog = second.GetRequiredService<LauncherCatalog>();
            await catalog.LoadAsync();
            ICanvasItemRepository items = second.GetRequiredService<ICanvasItemRepository>();
            Assert.Equal(["Api", "Web"], await ShownAsync(old));
            Assert.Equal(["Api", "Web"], await ShownAsync(elsewhere));
            Assert.Equal("Environment 2", catalog.Data.Environment((await DataAsync(old)).EnvironmentId)!.Name);
            foreach (CanvasItem same in new[] { own, cleared, chosen, note })
            {
                Assert.Equal(same.TextContent, (await items.GetByIdAsync(same.Id))!.TextContent);
            }

            // Whatever is added to one card now is on that card alone.
            await catalog.AddAppsAsync([App("New")], (await DataAsync(own)).EnvironmentId);
            await catalog.AddAppsAsync([App("Newer")], (await DataAsync(old)).EnvironmentId);
            Assert.Equal(["Orders", "New"], await ShownAsync(own));
            Assert.Equal(["Api", "Web", "Newer"], await ShownAsync(old));
            Assert.Equal(["Api", "Web"], await ShownAsync(elsewhere));

            // "All services" that is chosen from now on stays.
            old.UpdateText(AllServices, Now);
            await items.SaveAsync(old);

            async Task<EnvironmentElementData> DataAsync(CanvasItem card) => EnvironmentElementCore.Load((await items.GetByIdAsync(card.Id))!.TextContent).Data;

            async Task<IEnumerable<string>> ShownAsync(CanvasItem card)
            {
                EnvironmentElementData data = await DataAsync(card);
                Assert.True(data.Own);
                return catalog.Data.Environment(data.EnvironmentId)!.Apps.Select(a => catalog.Data.App(a.AppId)!.Name);
            }
        }

        await using ServiceProvider third = Services(root.Path);
        await third.InitializeMaswaddaStorageAsync();
        Assert.Equal(AllServices, (await third.GetRequiredService<ICanvasItemRepository>().GetByIdAsync(old.Id))!.TextContent);
    }

    [Fact]
    public async Task AnOldCard_IsNeverEmptied_AndOneWithoutServicesStartsItsOwnList()
    {
        using var root = new TempFolder("MswEnvLists");
        CanvasItem old = null!, own = null!;
        string database;
        await using (ServiceProvider first = Services(root.Path))
        {
            await first.InitializeMaswaddaStorageAsync();
            database = first.GetRequiredService<MaswaddaStorageOptions>().DatabasePath;
            Board pad = Board.Create("Pad", null, Now);
            await first.GetRequiredService<IBoardRepository>().SaveAsync(pad);
            old = Card(pad, "Environment", AllServices);
            await first.GetRequiredService<ICanvasItemRepository>().SaveAsync(old);
            await ExecuteAsync(database, "DELETE FROM schema_migrations WHERE version = 331;");
            await first.InitializeMaswaddaStorageAsync();
            CanvasItem now = (await first.GetRequiredService<ICanvasItemRepository>().GetByIdAsync(old.Id))!;
            Assert.Equal(EnvironmentElementCore.Empty().Save(), now.TextContent);

            // Every service is in the own list of another card: the old card keeps what it showed.
            Guid list = Guid.NewGuid();
            await first.GetRequiredService<LauncherCatalog>().AddAppsAsync([App("Api")], list, newName: "Environment");
            own = Card(pad, "Environment", Stored(c => c.SetOwn(list)));
            old.UpdateText(AllServices, Now);
            await first.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync([old, own]);
        }

        await ExecuteAsync(database, "DELETE FROM schema_migrations WHERE version = 331;");
        await using ServiceProvider second = Services(root.Path);
        await second.InitializeMaswaddaStorageAsync();
        LauncherCatalog catalog = second.GetRequiredService<LauncherCatalog>();
        await catalog.LoadAsync();
        EnvironmentElementData data = EnvironmentElementCore.Load((await second.GetRequiredService<ICanvasItemRepository>().GetByIdAsync(old.Id))!.TextContent).Data;
        Assert.Single(catalog.Data.Environment(data.EnvironmentId)!.Apps);
        Assert.Equal(2, catalog.Data.Environments.Count);
    }

    private static string Stored(Action<EnvironmentElementCore> change)
    {
        var core = new EnvironmentElementCore();
        change(core);
        return core.Save();
    }

    private static LauncherApp App(string name) => new() { Id = Guid.NewGuid(), Name = name, Path = @"C:\pretend\" + name };

    private static CanvasItem Card(Board pad, string title, string? text) =>
        CanvasItem.Create(pad.Id, CanvasItemType.Environment, title, CanvasRect.Create(0, 0, 480, 340), StorageMode.Inline, Now, text);

    private static ServiceProvider Services(string data)
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = data });
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        return services.BuildServiceProvider();
    }

    private static async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
