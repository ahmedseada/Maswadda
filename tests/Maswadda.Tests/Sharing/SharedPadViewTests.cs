using System.Net;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.App.Sharing;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Infrastructure.Sharing;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Sharing;

/// <summary>The guest's window without the window: the owner's pad on the normal board view, and the panels.</summary>
public sealed class SharedPadViewTests
{
    [Fact]
    public void TheOwnersPad_IsShownLive_AndTheGuestsOwnDatabaseStaysUntouched() => ElementScreen.OnUi(async () =>
    {
        CanvasItem note = null!, picture = null!, frame = null!;
        await using SqliteBoardFixture guest = await SqliteBoardFixture.CreateAsync();
        await guest.LoadPadAsync("My own pad", id => CanvasItem.Create(id, CanvasItemType.Text, "Mine", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, DateTimeOffset.UnixEpoch));
        string database = Directory.GetFiles(guest.Root, "maswadda.db", SearchOption.AllDirectories).Single();
        string before = await ContentAsync(database);

        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            string png = Path.Combine(f.Root, "chart.png");
            await File.WriteAllBytesAsync(png, Picture());
            note = await f.AddAsync("Note", text: "one");
            picture = await f.AddAsync("Chart", CanvasItemType.Image, file: png);
            frame = await f.AddAsync("Steps", CanvasItemType.Frame, """{"description":"Pack first"}""");
            await f.AddAsync("Token", CanvasItemType.Secret, "hush");
            await f.Lines.SaveAsync(CanvasConnection.Create(f.Pad.Id, note.Id, picture.Id, f.Clock.UtcNow, "first"));
        });
        owner.Share.AskFirst = false;

        string data = Path.Combine(guest.Root, "Data");
        List<CopiedCard> copied = [];
        var view = new SharedPadViewModel(
            new PadVisit(new TcpShareTransport(), owner.Share.Link, "Sara", NullLogger.Instance, ShareFixture.Quick), new DispatcherBus(), new InMemorySettingsService(), new FakeDateTimeProvider(), data,
            (cards, _) =>
            {
                copied.AddRange(cards);
                return Task.FromResult("Copied.");
            });
        Assert.Equal("Connecting…", view.Notice);
        view.Start();
        await ShareFixture.Until(() => view.IsLive && view.Board.Items.OfType<ImageElementViewModel>().Any(i => i.ResolvedFilePath is not null && File.Exists(i.ResolvedFilePath)), "the pad and its picture did not come");

        Assert.Equal(("Release plan", "Shared by Omar", null), (view.Title, view.OwnerText, view.Notice));
        Assert.Contains("Sara (you)", view.PeopleText, StringComparison.Ordinal);
        Assert.Equal("first", Assert.Single(view.Board.Connections).Label);
        CanvasItemViewModel secret = view.Board.Items.Single(i => i.Title == "Secret");
        Assert.Equal((CanvasItemType.Text, SharedCards.HiddenText), (secret.ItemType, secret.TextContent));

        // Its ids are its own, so an owner who visits the own pad does not mix the two. A frame from before is a note here too.
        Assert.DoesNotContain(view.Board.Items, i => i.Id == note.Id || i.Id == picture.Id || i.Id == frame.Id);
        CanvasItemViewModel shownNote = view.Board.Items.Single(i => i.Title == "Note");
        Assert.Equal((CanvasItemType.Text, "Pack first"), (view.Board.Items.Single(i => i.Title == "Steps").ItemType, view.Board.Items.Single(i => i.Title == "Steps").TextContent));

        CanvasItem changed = (await owner.Items.GetByIdAsync(note.Id))!;
        changed.UpdateText("two", owner.Clock.UtcNow);
        await owner.Items.SaveAsync(changed);
        await ShareFixture.Until(() => shownNote.TextContent == "two", "a change did not reach the screen");
        Assert.DoesNotContain(view.Board.Items, i => i.IsSelected);

        // A change on the guest's side, by whatever way, stays on the screen: nothing is stored or sent.
        shownNote.TextContent = "mine now";
        await view.Board.CommitAllEditsAsync();
        Assert.Equal("two", (await owner.Items.GetByIdAsync(note.Id))!.TextContent);

        Assert.False(view.MayCopy);
        await view.CopyAsync([view.CardAt(1, 1)!]);
        Assert.Empty(copied);
        owner.Share.AllowCopy = true;
        await ShareFixture.Until(() => view.MayCopy, "the right to copy did not come");
        await ((AsyncRelayCommand)view.CopyAllCommand).ExecuteAsync(null);
        Assert.Equal(4, copied.Count);
        Assert.Equal((Picture().Length, ".png"), (copied.Single(c => c.File is not null).File!.Length, copied.Single(c => c.File is not null).Extension));

        string session = Assert.Single(Directory.GetDirectories(Path.Combine(data, "SharedPads")));
        GuestFolder.DeleteLeftovers(data);
        Assert.True(Directory.Exists(session));
        await owner.Share.DisposeAsync();
        await ShareFixture.Until(() => view.IsEnded, "the end did not come");
        Assert.Contains("stopped sharing", view.Notice, StringComparison.Ordinal);
        await view.DisposeAsync();
        Assert.False(Directory.Exists(session));

        // What a crash leaves goes at the next start.
        Directory.CreateDirectory(session);
        await File.WriteAllTextAsync(Path.Combine(session, "in-use"), string.Empty);
        GuestFolder.DeleteLeftovers(data);
        Assert.False(Directory.Exists(session));

        Assert.Equal(before, await ContentAsync(database));
        Assert.Equal("Mine", Assert.Single(guest.Board.Items).Title);
    });

    [Fact]
    public void ThePanel_StartsAsksAndStops() => ElementScreen.OnUi(async () =>
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync();
        IServiceProvider services = owner.Services;
        await using var shares = new PadShares(
            new TcpShareTransport(), owner.Boards, owner.Items, owner.Lines, new SqliteStoreChangeWatch((SqliteConnectionFactory)services.GetService(typeof(SqliteConnectionFactory))!),
            new SharedFiles((IVaultStorageService)services.GetService(typeof(IVaultStorageService))!, _ => null), NullLogger<PadShare>.Instance, ShareFixture.Quick);
        string? clipboard = null, name = null;
        using var panel = new SharePanelViewModel(owner.Pad.Id, "Release plan", "Omar", shares, new Loopback(), new DispatcherBus(), text => clipboard = text, used => name = used);
        Assert.False(panel.IsSharing);
        Assert.Null(name);

        await ((AsyncRelayCommand)panel.StartCommand).ExecuteAsync(null);
        await ShareFixture.Until(() => panel.IsSharing, "sharing did not start");
        Assert.Equal((true, false, "Omar"), (panel.AskFirst, panel.AllowCopy, name));
        panel.CopyLinkCommand.Execute(null);
        ShareLink link = ShareLink.Read(clipboard, out _)!;
        Assert.Equal("Copied", panel.CopyLinkText);

        ShareLink? joining = null;
        var join = new JoinViewModel("maswadda://join/", "Sara", new NoRegistry(), (l, _) => joining = l);
        join.JoinCommand.Execute(null);
        Assert.Null(joining);
        Assert.Contains("not complete", join.Problem);
        join.Link = clipboard!;
        join.JoinCommand.Execute(null);
        Assert.Equal(link, joining);

        Visitor sara = owner.Visit(link: joining);
        await ShareFixture.Until(() => panel.People is [{ IsWaiting: true, Name: "Sara" }], "the owner is not asked");
        panel.AllowCommand.Execute(panel.People[0].Id);
        await sara.UntilLiveAsync();
        await ShareFixture.Until(() => panel.People is [{ IsWaiting: false }], "the row did not change");

        panel.NewLinkCommand.Execute(null);
        await ShareFixture.Until(() => panel.CopyLinkText == "Copy link", "the new link is not shown");
        Assert.NotEqual(clipboard, panel.Link);
        await ((AsyncRelayCommand)panel.StopCommand).ExecuteAsync(null);
        await ShareFixture.Until(() => !panel.IsSharing, "sharing did not stop");
        Assert.Contains("stopped sharing", await sara.UntilEndedAsync());
    });

    [Fact]
    public async Task AClickedLink_IsHandedToTheRunningMaswadda()
    {
        string data = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string link = new ShareLink(IPEndPoint.Parse("192.168.1.20:5123"), ShareLink.NewSecret(), ShareLink.NewSecret()).Write();
        Assert.False(await JoinLinkPipe.HandOverAsync(link, data));

        using var stop = new CancellationTokenSource();
        var opened = new TaskCompletionSource<string>();
        Task listening = JoinLinkPipe.ListenAsync(data, opened.SetResult, stop.Token);
        Assert.True(await JoinLinkPipe.HandOverAsync(link, data));
        Assert.Equal(link, await opened.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        await stop.CancelAsync();
        await listening;
    }

    /// <summary>The database file with everything written into it, as one hash.</summary>
    private static async Task<string> ContentAsync(string database)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync();
        await using var file = new FileStream(database, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file));
    }

    internal static byte[] Picture()
    {
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(
            System.Windows.Media.Imaging.BitmapSource.Create(8, 8, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[64], 8)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    internal sealed class Loopback : IShareAddresses
    {
        public IReadOnlyList<ShareAddress> All() => [new ShareAddress(IPAddress.Loopback, "test")];
    }

    /// <summary>The tests never touch the registry.</summary>
    private sealed class NoRegistry : IJoinLinkRegistration
    {
        public bool IsRegistered => false;

        public void Register() => throw new InvalidOperationException();
    }

    /// <summary>Delivers on the thread of the test's screen.</summary>
    internal sealed class DispatcherBus : IUiDeliveryBus
    {
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

        public void Post<TMessage>(TMessage message) where TMessage : class
        {
        }

        public Task DeliverAsync<TMessage>(TMessage message, CancellationToken ct = default) where TMessage : class => Task.CompletedTask;

        public IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : class => new CancellationTokenSource();

        public Task RunOnUiAsync(Action uiAction, CancellationToken ct = default) => _dispatcher.InvokeAsync(uiAction, DispatcherPriority.Normal, ct).Task;
    }
}
