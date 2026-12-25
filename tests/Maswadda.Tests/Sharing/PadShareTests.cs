using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Infrastructure.Sharing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Sharing;

/// <summary>Owner and guest in one process, over real TLS on loopback and a real SQLite database.</summary>
public sealed class PadShareTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, .. new byte[700_000]];

    [Fact]
    public async Task WrongKey_WrongCertificate_AndNobodyThere_AreRefusedWithAClearText()
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync();
        ShareLink link = owner.Share.Link;

        string? wrongKey = await owner.Visit(link: link with { Key = ShareLink.NewSecret() }).UntilEndedAsync();
        Assert.Contains("does not work any more", wrongKey);
        Assert.DoesNotContain("Release plan", owner.Transport.AllText, StringComparison.Ordinal);

        // The guest finds out before it sends its key.
        int greeted = owner.Transport.Sent.Count;
        string? wrongCertificate = await owner.Visit(link: link with { Fingerprint = ShareLink.NewSecret() }).UntilEndedAsync();
        Assert.Contains("Something else answers", wrongCertificate);
        Assert.Equal(greeted, owner.Transport.Sent.Count);
        Assert.Empty(owner.Share.People);

        await owner.Share.DisposeAsync();
        Assert.Contains("not shared now", await owner.Visit(link: link).UntilEndedAsync());
    }

    [Fact]
    public async Task ManyWrongKeys_CloseTheDoorForAWhile_AlsoForTheRightOne()
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync(ShareFixture.Quick with { WrongKeysPerMinute = 3 });
        for (int i = 0; i < 3; i++)
        {
            await owner.Visit(link: owner.Share.Link with { Key = ShareLink.NewSecret() }).UntilEndedAsync();
        }

        Assert.Contains("does not take new people", await owner.Visit().UntilEndedAsync());
    }

    [Fact]
    public async Task AGuest_GetsNothingBeforeTheOwnerAllows_AndNothingWhenDenied()
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: f => f.AddAsync("First", text: "the text"));
        Visitor sara = owner.Visit("Sara");
        await ShareFixture.Until(() => sara.Visit.State == VisitState.Waiting, "not asked to wait");
        await owner.AddAsync("Second");
        await Task.Delay(200);
        Assert.Equal("""{"t":"wait"}""", owner.Transport.AllText);

        owner.Share.Deny(owner.Share.People.Single().Id);
        Assert.Contains("did not let you in", await sara.UntilEndedAsync());
        Assert.Empty(sara.Steps);
        Assert.DoesNotContain("First", owner.Transport.AllText, StringComparison.Ordinal);
        Assert.Empty(owner.Share.People);
    }

    [Fact]
    public async Task EveryWayOfChangingAPad_ReachesTheGuest()
    {
        CanvasItem first = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => first = await f.AddAsync("First", text: "one"));
        Visitor sara = await owner.EnterAsync();
        Assert.Equal("Release plan", sara.Look?.Title);
        Assert.Equal(1, sara.Cards[first.Id].V);

        // Through the service of the undo history, of tools and of conversions.
        CanvasItem second = owner.NewCard("Second");
        CanvasConnection line = CanvasConnection.Create(owner.Pad.Id, first.Id, second.Id, owner.Clock.UtcNow, "leads to");
        await owner.Services.GetRequiredService<ICardGraphRewriter>().ApplyAsync(new CardGraphEdit("Add", [second], [], [line], []));
        await ShareFixture.Until(() => sara.Cards.ContainsKey(second.Id) && sara.Lines.ContainsKey(line.Id), "a card and a line did not arrive");
        Assert.Equal("leads to", sara.Lines[line.Id].Label);

        // Straight into the database, as another program with the same database does.
        await using (SqliteConnection other = await owner.Services.GetRequiredService<SqliteConnectionFactory>().CreateOpenConnectionAsync())
        {
            await using SqliteCommand command = other.CreateCommand();
            command.CommandText = "UPDATE canvas_items SET title = 'Renamed' WHERE title = 'First'";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        await ShareFixture.Until(() => sara.Cards[first.Id].Title == "Renamed", "a direct change did not arrive");
        Assert.Equal(2, sara.Cards[first.Id].V);
        Assert.Equal(1, sara.Cards[second.Id].V);

        owner.Pad.Rename("New plan", owner.Clock.UtcNow);
        owner.Pad.SetCanvasBackgroundStyle("Grid", owner.Clock.UtcNow);
        await owner.Boards.SaveAsync(owner.Pad);
        await ShareFixture.Until(() => sara.Look is { Title: "New plan", Background: "Grid" }, "the pad's title and background did not arrive");

        await owner.Items.DeleteBatchAsync([second.Id]);
        await ShareFixture.Until(() => !sara.Cards.ContainsKey(second.Id) && sara.Lines.Count == 0, "a deleted card stayed");

        // Something on another pad changes the database, and nobody hears of it.
        int sent = owner.Transport.Sent.Count;
        Board otherPad = Board.Create("Salaries", null, owner.Clock.UtcNow);
        await owner.Boards.SaveAsync(otherPad);
        await Task.Delay(200);
        Assert.Equal(sent, owner.Transport.Sent.Count);

        await owner.Boards.DeleteAsync(owner.Pad.Id);
        Assert.Contains("stopped sharing", await sara.UntilEndedAsync());
        Assert.False(owner.Share.IsOn);
    }

    [Fact]
    public async Task ALostConnection_ComesBackByItself_WithOnlyWhatChanged()
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            await f.AddAsync("One");
            await f.AddAsync("Two");
        });
        Visitor sara = await owner.EnterAsync();
        CanvasItem two = (await owner.Items.GetByBoardIdAsync(owner.Pad.Id)).Single(i => i.Title == "Two");

        await owner.Transport.CutAllAsync();
        await ShareFixture.Until(() => sara.Visit.State == VisitState.Lost, "the guest did not notice");
        CanvasItem three = await owner.AddAsync("Three");
        await owner.Items.DeleteBatchAsync([two.Id]);
        owner.Share.NewLink();
        await sara.UntilLiveAsync();
        await ShareFixture.Until(() => sara.Cards.ContainsKey(three.Id), "the change in between is missing");

        Assert.Equal(["One", "Three"], sara.Cards.Values.Select(c => c.Title).Order());
        Assert.Equal(1, sara.Steps.Count(s => s.IsWhole));
        Assert.All(sara.Steps.Skip(1), s => Assert.DoesNotContain(s.Cards, c => c.Title == "One"));
        Assert.Equal(SharePersonState.Here, Assert.Single(owner.Share.People).State);
    }

    [Fact]
    public async Task Remove_EndsTheConnectionAtOnce_AndANewLinkClosesTheOldOne()
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync();
        owner.Share.AskFirst = false;
        Visitor sara = owner.Visit("Sara");
        Visitor omar = owner.Visit("Omar");
        await sara.UntilLiveAsync();
        await omar.UntilLiveAsync();
        await ShareFixture.Until(() => sara.Visit.People.Count == 3, "the guest does not see who is there");
        Assert.Equal("Omar", sara.Visit.People[0]);
        Assert.Contains("Omar (2)", sara.Visit.People);

        owner.Share.Remove(owner.Share.People.Single(p => p.Name == "Sara").Id);
        Assert.Contains("removed you", await sara.UntilEndedAsync());
        await ShareFixture.Until(() => omar.Visit.People.Count == 2, "the other guest still sees the removed one");
        await owner.AddAsync("Later");
        await ShareFixture.Until(() => omar.Cards.Count == 1, "the other guest was cut too");
        Assert.Empty(sara.Cards);

        // The removed one still has the link: it asks again instead of walking in.
        Assert.True(owner.Share.AskFirst);
        ShareLink old = owner.Share.Link;
        owner.Share.NewLink();
        Assert.Contains("does not work any more", await owner.Visit("Sara", old).UntilEndedAsync());
        Assert.Equal(VisitState.Live, omar.Visit.State);
    }

    [Fact]
    public async Task AGuestsChange_IsRefusedByTheOwnersSide()
    {
        CanvasItem card = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f => card = await f.AddAsync("First", text: "one"));
        owner.Share.AskFirst = false;
        await using IShareChannel wire = await new TcpShareTransport().ConnectAsync(owner.Share.Link, default);
        await wire.SendAsync(Hello(owner).Write(), default);
        Assert.Equal(ShareMessage.Changes, (await ReadUntilAsync(wire, ShareMessage.Changes)).T);

        await wire.SendAsync(
            new ShareMessage { T = ShareMessage.Edit, N = 1, Cards = [new SharedCard { Id = card.Id, V = 1, Kind = "Text", Title = "Mine", W = 100, H = 100 }], Right = "control" }.Write(), default);
        Assert.Equal("preview", (await ReadUntilAsync(wire, ShareMessage.Refused)).Why);
        Assert.Equal("First", (await owner.Items.GetByIdAsync(card.Id))!.Title);
        Assert.Single(await owner.Items.GetByBoardIdAsync(owner.Pad.Id));
    }

    [Theory]
    [InlineData("huge")]
    [InlineData("broken")]
    [InlineData("deep")]
    [InlineData("unknown")]
    [InlineData("early")]
    [InlineData("many")]
    [InlineData("slow")]
    [InlineData("version")]
    [InlineData("plain")]
    public async Task WhatIsNotAMessage_EndsThatConnectionOnly(string kind)
    {
        await using ShareFixture owner = await ShareFixture.CreateAsync(ShareFixture.Quick with { Greeting = TimeSpan.FromMilliseconds(500) }, f => f.AddAsync("First"));
        owner.Share.AskFirst = kind == "early";
        Visitor? sara = kind == "early" ? null : owner.Visit();
        if (sara is not null)
        {
            await sara.UntilLiveAsync();
        }

        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, owner.Share.Link.Address.Port);
        if (kind == "plain")
        {
            // A web browser that was sent here.
            await socket.GetStream().WriteAsync("GET / HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray());
            await EndsAsync(socket.GetStream());
        }
        else
        {
            await using var stream = new SslStream(socket.GetStream(), false, (_, _, _, _) => true);
            await stream.AuthenticateAsClientAsync("x");
            byte[] hello = Hello(owner).Write();
            switch (kind)
            {
                case "huge":
                    await stream.WriteAsync(new byte[] { 0x7F, 0xFF, 0xFF, 0xFF, (byte)'{' });
                    break;
                case "broken":
                    await stream.WriteAsync(Framed("{\"t\":\"hello\",\"v\":"u8.ToArray()));
                    break;
                case "deep":
                    await stream.WriteAsync(Framed(Encoding.UTF8.GetBytes("{\"t\":\"hello\",\"pad\":" + new string('[', 500) + new string(']', 500) + "}")));
                    break;
                case "unknown":
                    await stream.WriteAsync(Framed(hello));
                    await stream.WriteAsync(Framed("{\"t\":\"sql\"}"u8.ToArray()));
                    break;
                case "early":
                    await stream.WriteAsync(Framed(hello));
                    await stream.WriteAsync(Framed(new ShareMessage { T = ShareMessage.Edit }.Write()));
                    break;
                case "many":
                    await stream.WriteAsync(Framed(hello));
                    byte[] ping = Framed(new ShareMessage { T = ShareMessage.Ping }.Write());
                    await stream.WriteAsync(Enumerable.Repeat(ping, 500).SelectMany(p => p).ToArray());
                    break;
                case "slow":
                    await stream.WriteAsync(Framed(hello)[..20]);
                    break;
                case "version":
                    await stream.WriteAsync(Framed((Hello(owner) with { V = ShareLink.Version + 1 }).Write()));
                    break;
            }

            string answer = await EndsAsync(stream);
            Assert.Equal(kind == "version", answer.Contains("\"why\":\"version\"", StringComparison.Ordinal));
        }

        if (sara is not null)
        {
            await owner.AddAsync("Second");
            await ShareFixture.Until(() => sara.Cards.Count == 2, "the share did not survive");
        }
    }

    [Fact]
    public async Task Pictures_ComeOnRequest_OtherFilesOnlyWithTheRightToCopy()
    {
        CanvasItem picture = null!, disguised = null!, file = null!;
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            string png = Path.Combine(f.Root, "chart.png"), text = Path.Combine(f.Root, "keys.png"), zip = Path.Combine(f.Root, "notes.zip");
            await File.WriteAllBytesAsync(png, Png);
            await File.WriteAllTextAsync(text, "no picture");
            await File.WriteAllBytesAsync(zip, [1, 2, 3]);
            await File.WriteAllBytesAsync(Path.Combine(f.Root, "sea.png"), Png[..100]);
            picture = await f.AddAsync("Chart", CanvasItemType.Image, file: png);
            disguised = await f.AddAsync("Keys", CanvasItemType.Image, file: text);
            file = await f.AddAsync("Notes", CanvasItemType.File, file: zip);
        }, background: """spec:{"patternId":"Dots","imageKey":"bg:sea.png","dim":0.5}""");
        Visitor sara = await owner.EnterAsync();
        SharedFile Of(CanvasItem item) => sara.Cards[item.Id].File!;

        Assert.Equal(Png, await sara.Visit.FetchAsync(picture.Id, Of(picture), default));
        Assert.Equal(Png[..100], await sara.Visit.FetchAsync(Guid.Empty, sara.Look!.Picture!, default));
        Assert.DoesNotContain("sea.png", owner.Transport.AllText, StringComparison.Ordinal);
        Assert.Contains("dim", sara.Look.Background, StringComparison.Ordinal);
        Assert.Null(await sara.Visit.FetchAsync(disguised.Id, Of(disguised), default));
        Assert.Null(await sara.Visit.FetchAsync(file.Id, Of(file), default));
        Assert.Null(await sara.Visit.FetchAsync(picture.Id, new SharedFile("0123"), default));

        owner.Share.AllowCopy = true;
        await ShareFixture.Until(() => sara.Visit.MayCopy, "the right did not arrive");
        Assert.Equal([1, 2, 3], await sara.Visit.FetchAsync(file.Id, Of(file), default));
    }

    [Fact]
    public async Task ALargePad_ComesInPartsAndIsShownAsOne()
    {
        string text = string.Concat(Enumerable.Repeat("مراجعة النسخة ", 20_000));
        await using ShareFixture owner = await ShareFixture.CreateAsync(before: async f =>
        {
            for (int i = 0; i < 12; i++)
            {
                await f.AddAsync($"Card {i}", text: text);
            }

            await f.AddAsync("Endless", text: new string('x', 3_000_000));
        });
        Visitor sara = await owner.EnterAsync();
        Assert.Single(sara.Steps);
        Assert.Equal(12, sara.Cards.Values.Count(c => c.Text == text.Trim()));
        Assert.Equal(SharedCard.Hidden, sara.Cards.Values.Single(c => c.Title == "Endless").Kind);
        Assert.All(owner.Transport.Sent, m => Assert.InRange(m.Length, 1, ShareMessage.MaxFromOwner));
        Assert.True(owner.Transport.Sent.Count > 5);
    }

    [Fact]
    public void Links_AreReadOrRefusedInPlainWords()
    {
        var link = new ShareLink(IPEndPoint.Parse("192.168.1.20:5123"), ShareLink.NewSecret(), ShareLink.NewSecret());
        Assert.Equal(link, ShareLink.Read($"  {link.Write()}\n", out string? none));
        Assert.Null(none);
        Assert.DoesNotContain(link.Key, link.ToString(), StringComparison.Ordinal);
        Assert.Null(ShareLink.Read(link.Write().Replace($"join/{ShareLink.Version}", "join/1", StringComparison.Ordinal), out string? version));
        Assert.Equal(ShareLink.VersionProblem, version);
        Assert.Null(ShareLink.Read(link.Write()[..^5], out string? cut));
        Assert.Contains("not complete", cut);
        Assert.Null(ShareLink.Read(CardLink.To(Guid.NewGuid(), Guid.NewGuid()), out string? card));
        Assert.Contains("not the link of a shared pad", card);
    }

    [Fact]
    public void Addresses_SkipWhatOnlyThisComputerCanReach_AndKeepAVpn()
    {
        static AdapterAddress Adapter(string address, string name, bool hasGateway = false, System.Net.NetworkInformation.NetworkInterfaceType type = System.Net.NetworkInformation.NetworkInterfaceType.Ethernet) =>
            new(IPAddress.Parse(address), name, name, type, hasGateway);
        IReadOnlyList<ShareAddress> chosen = NetworkShareAddresses.Choose(
        [
            Adapter("127.0.0.1", "Loopback Pseudo-Interface"), Adapter("172.20.0.1", "vEthernet (WSL)"), Adapter("169.254.3.4", "Ethernet 3"), Adapter("192.168.56.1", "VirtualBox Host-Only"),
            Adapter("10.8.0.2", "Office VPN", type: System.Net.NetworkInformation.NetworkInterfaceType.Ppp), Adapter("192.168.1.20", "Wi-Fi", hasGateway: true), Adapter("fe80::1", "Wi-Fi", hasGateway: true)
        ]);
        Assert.Equal(["192.168.1.20", "10.8.0.2"], chosen.Select(a => a.Address.ToString()));
        Assert.StartsWith("VPN", chosen[1].Network, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => new TcpShareTransport().Listen(IPAddress.Any, (_, _) => Task.CompletedTask));
    }

    private static ShareMessage Hello(ShareFixture owner) => new() { T = ShareMessage.Hello, V = ShareLink.Version, Key = owner.Share.Link.Key, Name = "Raw" };

    private static async Task<ShareMessage> ReadUntilAsync(IShareChannel wire, string kind)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            ShareMessage message = ShareMessage.Read((await wire.ReceiveAsync(() => ShareMessage.MaxFromOwner, limit.Token))!);
            if (message.T == kind)
            {
                return message;
            }
        }
    }

    private static byte[] Framed(byte[] message) => [(byte)(message.Length >> 24), (byte)(message.Length >> 16), (byte)(message.Length >> 8), (byte)message.Length, .. message];

    /// <summary>Reads until the other side closes.</summary>
    private static async Task<string> EndsAsync(Stream stream)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var all = new MemoryStream();
        try
        {
            await stream.CopyToAsync(all, limit.Token);
        }
        catch (IOException)
        {
            // Closed hard is closed too.
        }

        return Encoding.UTF8.GetString(all.ToArray());
    }
}
