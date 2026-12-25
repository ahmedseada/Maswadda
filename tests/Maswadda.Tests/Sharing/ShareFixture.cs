using System.Net;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Infrastructure.Sharing;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Sharing;

/// <summary>An owner's real SQLite database in a temp folder, and a share of one pad over real TLS on loopback only.</summary>
internal sealed class ShareFixture : IAsyncDisposable
{
    public static readonly ShareOptions Quick = new() { Watch = TimeSpan.FromMilliseconds(20) };

    private readonly ServiceProvider _services;
    private readonly List<PadVisit> _visits = [];

    private ShareFixture(string root, ServiceProvider services)
    {
        (Root, _services) = (root, services);
        Transport = new RecordingTransport(new TcpShareTransport());
    }

    public string Root { get; }
    public RecordingTransport Transport { get; }
    public FakeDateTimeProvider Clock { get; } = new();
    public Board Pad { get; private set; } = null!;
    public PadShare Share { get; private set; } = null!;
    public IServiceProvider Services => _services;
    public IBoardRepository Boards => _services.GetRequiredService<IBoardRepository>();
    public ICanvasItemRepository Items => _services.GetRequiredService<ICanvasItemRepository>();
    public IConnectionRepository Lines => _services.GetRequiredService<IConnectionRepository>();

    public static async Task<ShareFixture> CreateAsync(ShareOptions? options = null, Func<ShareFixture, Task>? before = null, string? background = null)
    {
        string root = Directory.CreateTempSubdirectory("MaswaddaShare_").FullName;
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(root, "Data") });
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        services.AddSingleton<ICardPlainTextProvider>(DefaultCardPlainTextProvider.Instance);
        services.AddSingleton<ICanvasChangeHistory, CanvasChangeHistory>();
        services.AddSingleton<ICardGraphRewriter, CardGraphRewriter>();
        var fixture = new ShareFixture(root, services.BuildServiceProvider());
        await fixture._services.InitializeMaswaddaStorageAsync();
        fixture.Pad = Board.Create("Release plan", null, fixture.Clock.UtcNow);
        if (background is not null)
        {
            fixture.Pad.SetCanvasBackgroundStyle(background, fixture.Clock.UtcNow);
        }

        await fixture.Boards.SaveAsync(fixture.Pad);
        if (before is not null)
        {
            await before(fixture);
        }

        fixture.Share = await fixture.StartAsync(fixture.Pad.Id, options);
        return fixture;
    }

    public Task<PadShare> StartAsync(Guid pad, ShareOptions? options = null) => PadShare.StartAsync(
        pad, "Omar", IPAddress.Loopback, Transport, Boards, Items, Lines, Watch, Files, NullLogger.Instance, options ?? Quick);

    public PadShares NewShares(ShareOptions? options = null) => new(Transport, Boards, Items, Lines, Watch, Files, NullLogger<PadShare>.Instance, options ?? Quick);

    private SqliteStoreChangeWatch Watch => new(_services.GetRequiredService<SqliteConnectionFactory>());

    private SharedFiles Files => new(_services.GetRequiredService<IVaultStorageService>(), key => key.StartsWith("bg:", StringComparison.Ordinal) ? Path.Combine(Root, key[3..]) : null);

    public CanvasItem NewCard(string title, CanvasItemType type = CanvasItemType.Text, string? text = null, string? file = null, string? metadata = null) => CanvasItem.Create(
        Pad.Id, type, title, CanvasRect.Create(0, 0, 300, 200), file is null ? StorageMode.Inline : StorageMode.ExternalLinked, Clock.UtcNow, text,
        filePath: file, originalFileName: file is null ? null : Path.GetFileName(file), metadata: metadata);

    public async Task<CanvasItem> AddAsync(string title, CanvasItemType type = CanvasItemType.Text, string? text = null, string? file = null)
    {
        CanvasItem card = NewCard(title, type, text, file);
        await Items.SaveAsync(card);
        return card;
    }

    public Visitor Visit(string name = "Sara", ShareLink? link = null, IShareTransport? transport = null, ShareOptions? options = null)
    {
        var visit = new PadVisit(transport ?? new TcpShareTransport(), link ?? Share.Link, name, NullLogger.Instance, options ?? Quick);
        _visits.Add(visit);
        var visitor = new Visitor(visit);
        visit.Start();
        return visitor;
    }

    /// <summary>A guest who is let in.</summary>
    public async Task<Visitor> EnterAsync(string name = "Sara")
    {
        Visitor visitor = Visit(name);
        await Until(() => Share.People.Any(p => p.Name == name && p.State == SharePersonState.Waiting), "the guest did not ask");
        Share.Allow(Share.People.Single(p => p.Name == name).Id);
        await visitor.UntilLiveAsync();
        return visitor;
    }

    /// <summary>A guest who may edit.</summary>
    public async Task<Visitor> EnterWithControlAsync(string name = "Sara")
    {
        Visitor visitor = await EnterAsync(name);
        Share.SetRight(Share.People.Single(p => p.Name == name).Id, ShareRight.Control);
        await Until(() => visitor.Visit.MayEdit, "the right did not arrive");
        return visitor;
    }

    public static async Task Until(Func<bool> condition, string problem)
    {
        for (int i = 0; i < 1000; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail(problem);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (PadVisit visit in _visits)
        {
            await visit.DisposeAsync();
        }

        await Share.DisposeAsync();
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}

/// <summary>A guest that keeps the pad it was told about.</summary>
internal sealed class Visitor
{
    private readonly Lock _gate = new();
    private Dictionary<Guid, SharedCard> _cards = [];
    private Dictionary<Guid, SharedLine> _lines = [];

    public Visitor(PadVisit visit)
    {
        Visit = visit;
        visit.EditRefused += refused =>
        {
            lock (_gate)
            {
                Refused = [.. Refused, refused];
            }
        };
        visit.Stepped += step =>
        {
            lock (_gate)
            {
                Steps.Add(step);
                Dictionary<Guid, SharedCard> cards = step.IsWhole ? [] : new(_cards);
                Dictionary<Guid, SharedLine> lines = step.IsWhole ? [] : new(_lines);
                step.Gone.ToList().ForEach(id => (cards.Remove(id), lines.Remove(id)).ToString());
                step.Cards.ToList().ForEach(c => cards[c.Id] = c);
                step.Lines.ToList().ForEach(l => lines[l.Id] = l);
                (_cards, _lines, Look) = (cards, lines, step.Look ?? Look);
            }
        };
    }

    public PadVisit Visit { get; }
    public IReadOnlyList<RefusedEdit> Refused { get; private set; } = [];

    /// <summary>Sends an edit and waits for the answer of the owner's side; null when it was taken.</summary>
    public async Task<string?> EditAsync(IReadOnlyList<SharedCard>? cards = null, IReadOnlyList<SharedLine>? lines = null, IReadOnlyList<Guid>? drops = null)
    {
        int refused = Refused.Count;
        Assert.True(Visit.Edit(cards ?? [], lines ?? [], drops ?? []), "the guest may not edit");
        await ShareFixture.Until(() => Visit.UnsavedCount == 0, "the owner's side did not answer");
        await Task.Delay(20); // the refusal is told right after the count
        return Refused.Skip(refused).SingleOrDefault()?.Why;
    }

    public List<PadVisitStep> Steps { get; } = [];
    public SharedPadLook? Look { get; private set; }

    public IReadOnlyDictionary<Guid, SharedCard> Cards
    {
        get
        {
            lock (_gate)
            {
                return _cards;
            }
        }
    }

    public IReadOnlyDictionary<Guid, SharedLine> Lines
    {
        get
        {
            lock (_gate)
            {
                return _lines;
            }
        }
    }

    public Task UntilLiveAsync() => ShareFixture.Until(() => Visit.State == VisitState.Live, $"the guest did not get in: {Visit.Problem}");

    public async Task<string?> UntilEndedAsync()
    {
        await ShareFixture.Until(() => Visit.State == VisitState.Ended, "the visit did not end");
        return Visit.Problem;
    }
}

/// <summary>Keeps every message the owner's side sends, as it is before the encryption, and can cut the connections.</summary>
internal sealed class RecordingTransport(IShareTransport inner) : IShareTransport
{
    private readonly List<IShareChannel> _open = [];

    public List<byte[]> Sent { get; } = [];

    public string AllText
    {
        get
        {
            lock (Sent)
            {
                return string.Join('\n', Sent.Select(System.Text.Encoding.UTF8.GetString));
            }
        }
    }

    public IShareListener Listen(IPAddress address, Func<IShareChannel, CancellationToken, Task> serve) => inner.Listen(address, async (channel, ct) =>
    {
        lock (_open)
        {
            _open.Add(channel);
        }

        await serve(new Channel(channel, Sent), ct);
    });

    public Task<IShareChannel> ConnectAsync(ShareLink link, CancellationToken ct) => inner.ConnectAsync(link, ct);

    public async Task CutAllAsync()
    {
        List<IShareChannel> open;
        lock (_open)
        {
            open = [.. _open];
            _open.Clear();
        }

        foreach (IShareChannel channel in open)
        {
            await channel.DisposeAsync();
        }
    }

    private sealed class Channel(IShareChannel inner, List<byte[]> sent) : IShareChannel
    {
        public string Remote => inner.Remote;

        public Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
        {
            lock (sent)
            {
                sent.Add(message.ToArray());
            }

            return inner.SendAsync(message, ct);
        }

        public Task<byte[]?> ReceiveAsync(Func<int> maxLength, CancellationToken ct) => inner.ReceiveAsync(maxLength, ct);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
