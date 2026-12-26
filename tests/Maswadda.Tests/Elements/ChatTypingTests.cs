using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>Typing into the real message box of a chat, in a real window with the keyboard focus, on a desktop nobody sees.</summary>
public sealed class ChatTypingTests
{
    private const uint KeyDown = 0x100;
    private const uint Char = 0x102;

    [Theory]
    [InlineData("@", "ho", "“Hosting” ")]
    [InlineData("ask about @", "ho", "ask about “Hosting” ")]
    [InlineData("متى @", "رح", "متى “رحلة” ")]
    public void TypingAt_OpensTheList_MoreLettersFilterIt_AndEnterPicks(string first, string more, string after) => OnChat(async (chat, box, press) =>
    {
        await press(first);
        Assert.Equal(first, box.Text);
        Assert.Equal(["Hosting", "Photo", "رحلة"], chat.Message.Choices.Select(c => c.Title).Order(StringComparer.Ordinal));
        await press(more);
        Assert.Contains(after.Contains("Hosting", StringComparison.Ordinal) ? "Hosting" : "رحلة", chat.Message.Choices[0].Title, StringComparison.Ordinal);
        await press("\r");
        Assert.Equal((after, after.Length), (box.Text, box.CaretIndex));
        Assert.False(chat.Message.IsListOpen);
        Assert.Single(chat.Cards, c => c.IsChosen);
    });

    [Fact]
    public void ANameThatIsNotThere_IsSaidInALine_AndAnAddressIsNoMention() => OnChat(async (chat, box, press) =>
    {
        await press("a@b @zz");
        Assert.Equal((false, "No card is called “zz”."), (chat.Message.IsChoosing, chat.Message.Nothing));
        await press("\u001b");
        Assert.False(chat.Message.IsListOpen);
        await press("\r");
        Assert.Equal("a@b @zz", Assert.Single(chat.Turns).Question); // Enter sends as usual
    });

    [Fact]
    public void OnAPadWithoutOtherCards_TheListSaysSo() => OnChat(async (chat, _, press) =>
    {
        await press("@");
        Assert.Equal("This pad has no other cards yet.", chat.Message.Nothing);
        Assert.True(ChatInputBox.CloseList()); // the window asks first, before it closes a panel
        Assert.False(ChatInputBox.CloseList());
    }, others: false);

    [Fact]
    public void TheModel_CanBeChosenOnACardThatIsNotSelected_WhileTheFitIsStillWorkedOut() => OnChat(async (chat, box, _) =>
    {
        await Presentation.AskPadsPanelTests.UntilAsync(() => chat.ModelChoice.Options.Count == 2);
        Assert.False(chat.IsSelected);
        ComboBox models = Find<ComboBox>(PresentationSource.FromVisual(box)!.RootVisual)!;
        Assert.True(models.IsVisible);
        Assert.Same(chat.ModelChoice.Options[0], models.SelectedItem);
        models.IsDropDownOpen = true;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        models.SelectedIndex = 1;
        Assert.Equal(Presentation.ChatModelChoiceTests.Small.Id, ChatElementCore.Load(chat.TextContent).Data.ModelPath);
    });

    private static void OnChat(Func<ChatElementViewModel, ChatInputBox, Func<string, Task>, Task> test, bool others = true) => ElementScreen.OnHiddenDesktop(async () =>
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(appServices: h => new DictionaryServiceProvider(h.Services)
            .Add<IDateTimeProvider>(h.Clock).Add(new ChatModelListing(new Presentation.ChatModelChoiceTests.Installed(Presentation.ChatModelChoiceTests.Small) { Fits = new() }))
            .Add(new ChatCardAnswers(new Silent(), h.Items, h.Clock, new Sharing.SharedPadViewTests.DispatcherBus(), new RecordingNotificationCenter())));
        Board pad = await h.CreatePadAsync("Pad");
        foreach ((string title, CanvasItemType type) in new[] { ("Hosting", CanvasItemType.Text), ("رحلة", CanvasItemType.Text), ("Photo", CanvasItemType.Image) }.Where(_ => others)
            .Append(("Hidden", CanvasItemType.Secret)).Append(("Chat", CanvasItemType.Chat)))
        {
            await h.Items.SaveAsync(CanvasItem.Create(pad.Id, type, title, CanvasRect.Create(0, 0, 420, 520), StorageMode.Inline, h.Clock.UtcNow,
                textContent: type == CanvasItemType.Chat ? new ChatElementCore().Save() : "text"));
        }

        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        var chat = (ChatElementViewModel)h.Board.Items.Single(i => i.ItemType == CanvasItemType.Chat);
        Border host = ElementScreen.Host(new ContentControl { Content = chat, Focusable = false });
        host.Resources = ElementScreen.LoadResources("Light");
        using var window = new HwndSource(new HwndSourceParameters("typing") { WindowStyle = unchecked((int)0x90000000), Width = 420, Height = 520 }) { RootVisual = host };
        await ElementScreen.ShowAsync(host, new Size(420, 520));
        ChatInputBox box = Find<ChatInputBox>(host)!;
        Assert.Same(box, Keyboard.Focus(box));

        await test(chat, box, async text =>
        {
            foreach (char c in text)
            {
                if (c is '\r' or '\u001b')
                {
                    PostMessage(window.Handle, KeyDown, c, 0);
                }

                PostMessage(window.Handle, Char, c, 0);
                await Task.Delay(20);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
        });
    });

    private static T? Find<T>(DependencyObject root)
        where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root)).Select(i => VisualTreeHelper.GetChild(root, i)).Select(c => c as T ?? Find<T>(c)).FirstOrDefault(c => c is not null);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    private sealed class Silent : IChatCardPort
    {
        public Task<AiResult<ChatCardReply>> ReplyAsync(
            ChatCardRequest request, IProgress<string>? preview = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<ChatCardReply>.Fail("no model"));
    }
}
