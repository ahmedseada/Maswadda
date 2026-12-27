using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Application.Teams;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Repositories;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Teams;

/// <summary>The Teams Chat card over a pretend Microsoft in memory. Real Teams is never contacted.</summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class TeamsChatCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly TeamsKit _kit = new();
    private readonly List<string> _opened = [];
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(appServices: h =>
            new DictionaryServiceProvider(h.Services).Add<ITeamsPort>(_kit.Port).Add(new TeamsOutboxes()).Add<IDateTimeProvider>(_kit.Clock).Add<ISettingsService>(_kit.Settings));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        _kit.Dispose();
    }

    // ---------------------------------------------------------------- the whole way

    [Fact]
    public void FromTheSignInToAnAnswer() => HiddenDesktop.Run(async () =>
    {
        TeamsChatElementViewModel card = await AddAsync(null);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        await Eventually.TrueAsync(() => card.ShowsSignIn);
        Assert.Empty(_kit.Web.Requests);

        _kit.OfferSignIn();
        _kit.OfferChats();
        _kit.OfferMessages(TeamsKit.Message(2, "<p>Is it out?</p>", kind: "html"), TeamsKit.Message(1, "Good morning"));
        _kit.TakeMessages();
        _kit.Typing = new TaskCompletionSource();
        Task signingIn = RunAsync(card.SignInCommand);
        await Eventually.TrueAsync(() => card.HasCode);
        Assert.Equal(("GJJQ5VR8K", "https://microsoft.com/devicelogin"), (card.Code, card.CodePage));
        _kit.Typing.SetResult();
        await signingIn;
        await Eventually.TrueAsync(() => card.ShowsChoosing && card.Chats.Count == 3);
        card.Search = "SARA rel";
        Assert.Equal("Release team", Assert.Single(card.Chats).Name);
        await RunAsync(card.PickFirstCommand);
        await Eventually.TrueAsync(() => card.ShowsChat && card.Rows.Count == 2);
        Assert.Equal(["Good morning", "Is it out?"], card.Rows.Select(r => r.Message.Text));
        Assert.Equal([true, false], card.Rows.Select(r => r.ShowsName));

        await HiddenDesktop.SettleAsync();
        TeamsMessageBox box = SmallCard.In<TeamsMessageBox>(chrome).Single();
        box.Focus();
        await HiddenDesktop.TypeAsync(window, "Yes");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await Eventually.TrueAsync(() => _kit.Sent == 1 && card.Rows.Count == 3 && card.Rows[2].State == TeamsSendState.Sent);
        Assert.Equal((string.Empty, "Yes", true), (card.Draft, card.Rows[2].Message.Text, card.Rows[2].IsMine));
        box.Text = "one";
        box.CaretIndex = 3;
        EditingCommands.EnterLineBreak.Execute(null, box); // Shift+Enter
        Assert.Equal("one\r\n", card.Draft);
        Assert.Equal(1, _kit.Sent);

        // The card keeps which chat, and nothing else.
        string stored = (await _h.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.Equal(["chatId", "name"], JsonDocument.Parse(stored).RootElement.EnumerateObject().Select(p => p.Name));
        window.Close();
    });

    [Fact]
    public async Task WithoutAnApplicationId_TheCardSaysWhereItGoes()
    {
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsClientId = null });
        TeamsChatElementViewModel card = await AddAsync(null);
        card.Look(true);
        await card.Reading;
        Assert.True(card.ShowsNotSetUp);
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsClientId = TeamsKit.ClientId });
        await Eventually.TrueAsync(() => card.ShowsSignIn);
        Assert.Empty(_kit.Web.Requests);
    }

    // ---------------------------------------------------------------- when Microsoft is asked

    [Fact]
    public async Task Messages_AreReadOnlyWhenTheUserLooks_NeverByATimer()
    {
        TeamsChatElementViewModel card = await OpenAsync(TeamsKit.Message(1, "one"));
        Assert.Equal(1, _kit.Looks);
        _kit.Clock.UtcNow += TimeSpan.FromHours(3);
        await Task.Delay(1500);
        Assert.Equal(1, _kit.Looks); // time alone asks nothing

        card.Look(true);
        await card.Reading;
        Assert.Equal(2, _kit.Looks);
        _kit.Clock.UtcNow += TimeSpan.FromSeconds(10);
        card.Look(true); // back again at once
        await card.Reading;
        Assert.Equal(2, _kit.Looks);
        _kit.OfferMessages(TeamsKit.Message(2, "two"), TeamsKit.Message(1, "one, better", more: ""","lastEditedDateTime":"2026-12-27T08:10:00Z" """));
        await RunAsync(card.RefreshCommand);
        await RunAsync(card.RefreshCommand); // a second click at once
        Assert.Equal(3, _kit.Looks);
        Assert.Equal(["one, better", "two"], card.Rows.Select(r => r.Message.Text));
        Assert.Contains("edited", card.Rows[0].TimeText, StringComparison.Ordinal);

        card.Look(false);
        _kit.Clock.UtcNow += TimeSpan.FromHours(3);
        await Task.Delay(500);
        Assert.Equal(3, _kit.Looks);
        Assert.DoesNotContain(typeof(TeamsChatElementViewModel).Assembly.GetTypes().Where(t => t.Name.Contains("Teams", StringComparison.Ordinal)).SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic)),
            f => f.FieldType.Name.Contains("Timer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AGap_IsNotHidden_AndAProblemIsSaid()
    {
        TeamsChatElementViewModel card = await OpenAsync(TeamsKit.Message(2, "two"), TeamsKit.Message(1, "one"));
        _kit.OfferMessages(TeamsKit.Message(40, "forty"), TeamsKit.Message(39, "thirty-nine")); // none that the card knows
        await RefreshAsync(card);
        Assert.Equal(["thirty-nine", "forty"], card.Rows.Select(r => r.Message.Text));
        _kit.Web.IsOffline = true;
        await RefreshAsync(card);
        Assert.True(card.HasNote);
        Assert.Equal(2, card.Rows.Count);
        _kit.Web.IsOffline = false;
        await RefreshAsync(card);
        Assert.False(card.HasNote);
    }

    [Fact]
    public async Task AnotherAccount_StartsWithNothingOfTheFirst()
    {
        TeamsChatElementViewModel card = await OpenAsync(TeamsKit.Message(1, "for Omar"));
        card.Draft = "a draft of Omar";
        _kit.Web.Get($"{TeamsKit.Graph}me?$select=userPrincipalName", """{"userPrincipalName":"lina@fabrikam.com"}""");
        _kit.Web.Get($"{TeamsKit.Graph}me/chats", """{"error":{"code":"NotFound","message":"x"}}""", HttpStatusCode.NotFound);
        await _kit.SignIn.SignInAsync();
        await Eventually.TrueAsync(() => card.Rows.Count == 0 && card.HasNote);
        Assert.Equal(string.Empty, card.Draft);
        await _kit.SignIn.SignOutAsync();
        await Eventually.TrueAsync(() => card.ShowsSignIn);
        Assert.Equal(TeamsKit.Chat, Stored(card).ChatId);
    }

    // ---------------------------------------------------------------- sending

    [Fact]
    public async Task ALostAnswer_IsLookedForOnce_AndNeverSentAgainByItself()
    {
        TeamsChatElementViewModel card = await OpenAsync(TeamsKit.Message(1, "one"));
        _kit.TakeMessages();
        _kit.Web.LoseAnswerOf = HttpMethod.Post;
        await SendAsync(card, "did it go?");
        await card.Reading;
        TeamsMessageRow row = card.Rows[^1];
        Assert.Equal((TeamsSendState.Unsure, 1, 2), (row.State, _kit.Sent, _kit.Looks));
        Assert.Contains("may have been sent or not", row.StateText, StringComparison.Ordinal);

        // Later it is in the chat: the row becomes that message.
        _kit.OfferMessages(TeamsKit.Message(30, "<p>did it  go?</p>", "Omar", "html", minute: 59), TeamsKit.Message(1, "one"));
        await RefreshAsync(card);
        Assert.Equal((2, TeamsSendState.Sent, 1), (card.Rows.Count, card.Rows[^1].State, _kit.Sent));
        Assert.False(card.Rows[^1].HasStateText);
    }

    [Fact]
    public async Task ARefusedMessage_StaysWithTheReason_UntilTheUserSendsOrRemovesIt()
    {
        TeamsChatElementViewModel card = await OpenAsync(TeamsKit.Message(1, "one"));
        _kit.Web.Post($"{TeamsKit.Graph}chats/", """{"error":{"code":"Forbidden","message":"x"}}""", HttpStatusCode.Forbidden);
        await SendAsync(card, "first");
        await SendAsync(card, "second");
        Assert.All(card.Rows.Skip(1), r => Assert.Equal(TeamsSendState.Failed, r.State));
        Assert.Contains("Not sent.", card.Rows[1].StateText, StringComparison.Ordinal);
        Assert.Equal(2, _kit.Sent);
        await RunAsync(card.RemoveCommand, card.Rows[2]);
        _kit.TakeMessages();
        await RunAsync(card.SendAgainCommand, card.Rows[1]);
        await card.Sending;
        Assert.Equal((2, 3, TeamsSendState.Sent), (card.Rows.Count, _kit.Sent, card.Rows[1].State));
        await RunAsync(card.SendAgainCommand, card.Rows[1]); // it is sent; nothing happens
        Assert.Equal(3, _kit.Sent);
    }

    [Fact]
    public async Task ADraftAndAMessageOnItsWay_OutliveAnotherPad_ButAreNeverStored()
    {
        TeamsChatElementViewModel card = await OpenAsync(TeamsKit.Message(1, "one"));
        _kit.TakeMessages();
        var hold = new TaskCompletionSource();
        _kit.Web.Wait = _ => hold.Task;
        card.Draft = "on its way";
        await RunAsync(card.SendCommand);
        card.Draft = "half a sentence";
        Assert.Equal(TeamsSendState.Sending, card.Rows[^1].State);
        Board other = await _h.CreatePadAsync("Other");
        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        TeamsChatElementViewModel again = Card(card.Id);
        again.Look(true);
        await Eventually.TrueAsync(() => again.ShowsChat);
        Assert.Equal(("half a sentence", "on its way"), (again.Draft, again.Rows[^1].Message.Text));
        await RunAsync(again.PickCommand, new TeamsChat(TeamsKit.Other, "Sara", TeamsChatKind.OneToOne, "Sara"));
        Assert.Equal((string.Empty, 0), (again.Draft, again.Rows.Count)); // each chat has its own
        await RunAsync(again.PickCommand, new TeamsChat(TeamsKit.Chat, "Release team", TeamsChatKind.Group, "Sara"));
        Assert.Equal(("half a sentence", "on its way"), (again.Draft, again.Rows[^1].Message.Text));
        hold.SetResult();
        await Eventually.TrueAsync(() => again.Rows.Count == 2 && again.Rows[1].State == TeamsSendState.Sent);
        Assert.Equal(1, _kit.Sent);
        Assert.DoesNotContain("half", (await _h.Items.GetByIdAsync(card.Id))!.TextContent, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- older ones, links

    [Fact]
    public void ScrollingUp_BringsOlderOnes_AndTheScreenStaysWhereItIs() => HiddenDesktop.Run(async () =>
    {
        string next = $"{TeamsKit.Graph}me/chats/{Uri.EscapeDataString(TeamsKit.Chat)}/messages?$skiptoken=older";
        _kit.Web.Get($"{TeamsKit.Graph}me/chats/{Uri.EscapeDataString(TeamsKit.Chat)}/messages", TeamsKit.Messages(next, [.. Enumerable.Range(20, 20).Reverse().Select(i => TeamsKit.Message(i, $"message {i}"))]));
        _kit.Web.Get(next, TeamsKit.Messages(null, [.. Enumerable.Range(0, 20).Reverse().Select(i => TeamsKit.Message(i, $"message {i}"))]));
        await _kit.SignInAsync();
        TeamsChatElementViewModel card = await AddAsync(TeamsKit.Chat);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        await Eventually.TrueAsync(() => card.Rows.Count == 20);
        await HiddenDesktop.SettleAsync();
        TeamsMessagePane pane = SmallCard.In<TeamsMessagePane>(chrome).Single();
        Assert.True(pane.ScrollableHeight > 100);
        Assert.InRange(pane.ScrollableHeight - pane.VerticalOffset, 0, 1); // the newest one is in sight
        pane.ScrollToVerticalOffset(0);
        await Eventually.TrueAsync(() => card.Rows.Count == 40);
        await HiddenDesktop.SettleAsync();
        Assert.Equal(Enumerable.Range(0, 40).Select(i => $"message {i}"), card.Rows.Select(r => r.Message.Text));
        Assert.False(card.ShowsOlder);
        var first = (FrameworkElement)SmallCard.In<ItemsControl>(pane).Single().ItemContainerGenerator.ContainerFromIndex(20);
        Assert.InRange(first.TranslatePoint(new Point(), pane).Y, -10, 90); // what the user read is still there
        window.Close();
    });

    [Fact]
    public void LinksOpenOnAClick_AndPicturesAndFilesOpenTeams() => HiddenDesktop.Run(async () =>
    {
        await _kit.SignInAsync();
        _kit.OfferMessages(TeamsKit.Message(1, "<p>See <a href=\"https://example.com/plan\">the plan</a> 👍 <img src=\"https://graph.microsoft.com/x\"></p>", kind: "html"));
        TeamsChatElementViewModel card = await AddAsync(TeamsKit.Chat);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        await Eventually.TrueAsync(() => card.Rows.Count == 1);
        await HiddenDesktop.SettleAsync();
        TextBlock words = SmallCard.In<TextBlock>(chrome).Single(t => TeamsMessageText.GetRow(t) is not null);
        Hyperlink[] links = [.. ((Span)words.Inlines.FirstInline).Inlines.OfType<Hyperlink>()];
        Assert.Empty(_opened);
        foreach (Hyperlink link in links)
        {
            link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
        }

        Assert.Equal(["https://example.com/plan", TeamsAddress.Of(TeamsKit.Chat, card.Rows[0].Message.Id)], _opened);
        Assert.DoesNotContain(_kit.Web.Snapshot(), r => r.Address.AbsoluteUri.EndsWith("/x", StringComparison.Ordinal)); // the picture is not loaded
        window.Close();
    });

    // ---------------------------------------------------------------- private

    [Fact]
    public async Task NothingOfIt_GoesToModelsAgentsExportsOrGuests()
    {
        Assert.True(PrivateCards.Has(CanvasItemType.TeamsChat));
        Assert.False(ExportRules.Goes(CanvasItemType.TeamsChat));
        TeamsChatElementViewModel card = await OpenAsync(TeamsKit.Message(1, "between us"));
        card.Draft = "between us too";
        Assert.Null(card.AiContextText);
        string[] texts =
        [
            card.ToPlainText(), card.ToMarkdown(), card.ToFilledPlainText(), card.SearchText,
            BoardMarkdownExporter.CardMarkdown(card.Model, 1),
            JsonSerializer.Serialize(SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null)),
            DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model) ?? ""
        ];
        Assert.All(texts, t => Assert.False(t.Contains("between us", StringComparison.Ordinal) || t.Contains("Release team", StringComparison.Ordinal) || t.Contains("19:", StringComparison.Ordinal), t));

        int asked = _kit.Web.Snapshot().Length;
        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        _kit.Clock.UtcNow += TimeSpan.FromHours(1);
        card.Look(true);
        await RunAsync(card.RefreshCommand);
        await RunAsync(card.SendCommand);
        await RunAsync(card.SignInCommand);
        Assert.False(card.ShowsChat);
        Assert.Equal(asked, _kit.Web.Snapshot().Length);
    }

    // ---------------------------------------------------------------- speed and pictures

    [Fact]
    public void ManyMessagesAndASlowServer_NeverStallTheWindow() => HiddenDesktop.Run(async () =>
    {
        string address = $"{TeamsKit.Graph}me/chats/{Uri.EscapeDataString(TeamsKit.Chat)}/messages";
        for (int page = 0; page < 15; page++)
        {
            int from = 1000 - (page * 20);
            _kit.Web.Get(page == 0 ? address : $"{address}?$skiptoken=p{page}!", TeamsKit.Messages(page == 14 ? null : $"{address}?$skiptoken=p{page + 1}!", [.. Enumerable.Range(0, 20).Select(i =>
                TeamsKit.Message(from - i, $"<p>Message {from - i} 👍 with <a href=\"https://example.com/{i}\">a link</a> and {string.Concat(Enumerable.Repeat("some more words ", i))}</p>", i % 3 == 0 ? "Omar" : "Sara", "html", minute: (from - i) / 60))]));
        }

        _kit.Web.Wait = _ => Task.Delay(300);
        TeamsChatElementViewModel card = await AddAsync(TeamsKit.Chat);
        await SmallCard.ShowAsync(card);
        TimeSpan opening = await UiPause.LongestAsync(async () =>
        {
            await _kit.SignInAsync();
            await Eventually.TrueAsync(() => card.Rows.Count == 20);
        });
        TimeSpan older = await UiPause.LongestAsync(async () =>
        {
            while (card.ShowsOlder)
            {
                card.ReadOlder();
                await card.Reading;
                await HiddenDesktop.SettleAsync();
            }
        });
        Assert.Equal(300, card.Rows.Count);
        _kit.TakeMessages(70_000);
        TimeSpan sending = await UiPause.LongestAsync(async () =>
        {
            await SendAsync(card, "done");
            await HiddenDesktop.SettleAsync();
        });
        output.WriteLine($"Longest pause: signing in and opening {opening.TotalMilliseconds:F0} ms, older messages up to 300 {older.TotalMilliseconds:F0} ms, sending {sending.TotalMilliseconds:F0} ms");
        Assert.All([opening, older, sending], pause => Assert.InRange(pause, TimeSpan.Zero, UiPause.Allowed));
    });

    /// <summary>What to look at; saved when MASWADDA_TEST_PICTURES names a folder.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsClientId = null });
        await PictureAsync(await AddAsync(null), "not-set-up");
        await _kit.Settings.SaveAsync(_kit.Settings.Current with { AzureDevOpsClientId = TeamsKit.ClientId });
        await PictureAsync(await AddAsync(null), "signed-out");
        _kit.OfferSignIn();
        _kit.OfferChats();
        _kit.Typing = new TaskCompletionSource();
        TeamsChatElementViewModel card = await AddAsync(null);
        Task signingIn = Task.Run(_kit.SignIn.SignInAsync);
        await PictureAsync(card, "code", c => c.HasCode);
        _kit.Typing.SetResult();
        await signingIn;
        await PictureAsync(card, "choosing", c => c.Chats.Count == 3);
        _kit.OfferMessages(
            TeamsKit.Message(9, "<p>Great, thank you 👍</p>", "Sara", "html", minute: 40),
            TeamsKit.Message(8, "<p>The notes are in <a href=\"https://example.com/notes\">the plan</a>.</p>", "Omar", "html", ""","attachments":[{"id":"f1","contentType":"reference","name":"release-plan.docx"}]""", 38),
            TeamsKit.Message(7, "صباح الخير، هل ننشر النسخة اليوم؟", "Lina", minute: 31),
            """{"id":"6","messageType":"unknownFutureValue","createdDateTime":"2026-12-27T08:20:04Z","eventDetail":{"@odata.type":"#microsoft.graph.chatRenamedEventMessageDetail","chatDisplayName":"Release team"}}""",
            TeamsKit.Message(5, "Is there anything left before we publish it?", "Sara", minute: 10),
            TeamsKit.Message(4, "Good morning", "Sara", minute: 10));
        card = await AddAsync(TeamsKit.Chat);
        await PictureAsync(card, "chat", c => c.Rows.Count == 6);
        _kit.Web.Post($"{TeamsKit.Graph}chats/", """{"error":{"code":"Forbidden","message":"x"}}""", HttpStatusCode.Forbidden);
        card.Draft = "I publish it at noon";
        await RunAsync(card.SendCommand);
        await card.Sending;
        var hold = new TaskCompletionSource();
        _kit.Web.Wait = _ => hold.Task;
        card.Draft = "سأخبركم عندما تنتهي";
        await RunAsync(card.SendCommand);
        card.Draft = "And then";
        await PictureAsync(card, "sending-and-failed");
        hold.SetResult();
        await card.Sending;
        _kit.Web.Wait = null;
        TeamsChatElementViewModel arabic = await AddAsync(TeamsKit.Chat, "فريق الإصدار");
        arabic.Title = "محادثة";
        arabic.Direction = FlowDirection.RightToLeft;
        _kit.OfferMessages(TeamsKit.Message(9, "شكرا جزيلا 👍", "Omar", minute: 40), TeamsKit.Message(7, "صباح الخير، هل ننشر النسخة اليوم؟ الخطة في https://example.com/plan", "لينا", minute: 31));
        await PictureAsync(arabic, "arabic", c =>
        {
            c.Draft = "نعم، ننشرها اليوم";
            return c.Rows.Count == 2;
        });

        async Task PictureAsync(TeamsChatElementViewModel shown, string name, Func<TeamsChatElementViewModel, bool>? until = null)
        {
            (Window window, _) = await SmallCard.ShowAsync(shown, theme);
            (window.Width, window.Height) = (440, 540);
            window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
            await Eventually.TrueAsync(() => !shown.ShowsLoading && (until?.Invoke(shown) ?? true));
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
            window.Close();
        }
    });

    // ---------------------------------------------------------------- helpers

    private async Task<TeamsChatElementViewModel> OpenAsync(params string[] newestFirst)
    {
        await _kit.SignInAsync();
        _kit.OfferMessages(newestFirst);
        TeamsChatElementViewModel card = await AddAsync(TeamsKit.Chat);
        card.Look(true);
        await card.Reading;
        Assert.Equal(newestFirst.Length, card.Rows.Count);
        return card;
    }

    private async Task RefreshAsync(TeamsChatElementViewModel card)
    {
        _kit.Clock.UtcNow += TimeSpan.FromSeconds(5);
        await RunAsync(card.RefreshCommand);
    }

    private static async Task SendAsync(TeamsChatElementViewModel card, string text)
    {
        card.Draft = text;
        await RunAsync(card.SendCommand);
        await card.Sending;
    }

    private async Task<TeamsChatElementViewModel> AddAsync(string? chat, string name = "Release team")
    {
        var core = new TeamsChatElementCore(new TeamsChatElementData { ChatId = chat, Name = name });
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.TeamsChat, "Teams Chat", CanvasRect.Create(0, 0, 360, 460), StorageMode.Inline, _h.Clock.UtcNow, core.Save());
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return Card(item.Id);
    }

    private TeamsChatElementViewModel Card(Guid id)
    {
        TeamsChatElementViewModel card = _h.Board.Items.OfType<TeamsChatElementViewModel>().Single(c => c.Id == id);
        card.OpenAddress = _opened.Add;
        card.LookForLostAfter = TimeSpan.Zero;
        return card;
    }

    private static TeamsChatElementData Stored(TeamsChatElementViewModel card) => TeamsChatElementCore.Load(card.Model.TextContent).Data;

    private static async Task RunAsync(ICommand command, object? parameter = null)
    {
        switch (command)
        {
            case AsyncRelayCommand run:
                await run.ExecuteAsync(parameter);
                break;
            default:
                command.Execute(parameter);
                break;
        }
    }
}
