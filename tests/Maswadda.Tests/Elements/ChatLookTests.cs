using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.PadChat;
using Maswadda.App.ViewModels;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>The parts both chats share: the formatted answer, the empty chat, the actions under an answer and the message box.</summary>
public sealed class ChatLookTests
{
    [Fact]
    public void AnAnswer_KeepsTheBlocksThatDidNotChange_WhileItIsWritten_AndCodeCanBeCopied() => ElementScreen.OnUi(() =>
    {
        string? copied = null;
        var answer = new ChatAnswerText { IsNewest = true, CopyCommand = new RelayCommand<string>(t => copied = t) };
        answer.Markdown = "One **bold**.\n\nTw";
        Block first = answer.Document.Blocks.FirstBlock;
        answer.Markdown = "One **bold**.\n\nTwo.\n\n```sql\nselect 1\n```\n\n- a\n- b";
        Assert.Same(first, answer.Document.Blocks.FirstBlock);
        Assert.Equal(4, answer.Document.Blocks.Count);
        Assert.StartsWith("One bold.\r\nTwo.", new TextRange(answer.Document.ContentStart, answer.Document.ContentEnd).Text, StringComparison.Ordinal);

        var code = Assert.IsType<Section>(answer.Document.Blocks.ElementAt(2));
        var copy = (Button)((BlockUIContainer)code.Blocks.FirstBlock).Child;
        copy.Command.Execute(copy.CommandParameter);
        Assert.Equal("select 1", copied);

        answer.Markdown = "Shorter";
        Assert.Single(answer.Document.Blocks);
        return Task.CompletedTask;
    });

    [Fact]
    public void OlderAnswers_AreShownALittleLater() => ElementScreen.OnUi(async () =>
    {
        var answer = new ChatAnswerText { Markdown = "Old" };
        Assert.Empty(answer.Document.Blocks);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Single(answer.Document.Blocks);
    });

    [Fact]
    public void TheEmptyChat_SpeaksTheLanguageOfThePad_AndAnExampleFillsTheBoxWithoutSending()
    {
        int sent = 0;
        var message = new ChatMessageBox(new RelayCommand(() => sent++), () => [], _ => false, _ => { });
        foreach (ChatSubject subject in Enum.GetValues<ChatSubject>())
        {
            ChatStart english = ChatStart.For(subject, ["Hosting", "رحلة", "Meeting notes"], message), arabic = ChatStart.For(subject, ["رحلة الإسكندرية"], message);
            Assert.Equal((FlowDirection.LeftToRight, FlowDirection.RightToLeft), (english.Direction, arabic.Direction));
            Assert.Equal((3, 3), (english.Examples.Count, arabic.Examples.Count));
        }

        ChatStart start = ChatStart.For(ChatSubject.WholePad, ["رحلة"], message);
        start.UseCommand.Execute(start.Examples[0]);
        Assert.Equal((start.Examples[0], FlowDirection.RightToLeft, 0), (message.Text, message.Direction, sent));
    }

    [Fact]
    public void Copy_TakesTheAnswerOrTheCode_AndOnlyTheLastQuestionCanBeAskedAgain()
    {
        var clipboard = new FakeClipboardPort();
        var said = new RecordingNotificationCenter();
        PadChatTurn[] turns = [.. new[] { "a", "b" }.Select(q => new PadChatTurn(q, new AnswerPreview(q, new SynchronousUiDeliveryBus(), _ => { })))];
        ChatTurnRow.MarkLast(turns);
        Assert.Equal([false, false], turns.Select(t => t.CanRetry));
        ChatTurnRow.Copy(turns[1], clipboard, said);
        Assert.Null(clipboard.LastSetText);
        foreach (PadChatTurn turn in turns)
        {
            turn.End("The answer to " + turn.Question, null);
        }

        Assert.Equal([false, true], turns.Select(t => t.CanRetry));
        ChatTurnRow.Copy(turns[1], clipboard, said);
        Assert.Equal("The answer to b", clipboard.LastSetText);
        ChatTurnRow.Copy("select 1", clipboard, said);
        Assert.Equal("select 1", clipboard.LastSetText);
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("Dracula")]
    public void TheMessageBox_CanSendOnlyWithText_AndTurnsIntoStop(string theme) => ElementScreen.OnUi(async () =>
    {
        var message = new ChatMessageBox(new RelayCommand(() => { }), () => [], _ => false, _ => { });
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var composer = new ChatComposer { Message = message, Placeholder = "Ask", Style = (Style)resources["ChatComposerStyle"] };
        Border host = ElementScreen.Host(composer);
        host.Resources = resources;
        await ElementScreen.ShowAsync(host, new Size(300, 300));
        var send = (Button)composer.Template.FindName("Send", composer);
        Assert.False(send.IsEnabled);
        message.Text = "Hi";
        await ElementScreen.ShowAsync(host, new Size(300, 300));
        Assert.True(send.IsEnabled);
        double oneLine = composer.ActualHeight;
        message.Text = "Hi\nthere\nagain";
        await ElementScreen.ShowAsync(host, new Size(300, 300));
        Assert.True(composer.DesiredSize.Height > 0 && ((FrameworkElement)composer.Template.FindName("Box", composer)).ActualHeight > 60, $"{oneLine}");
        composer.ShowsStop = true;
        Assert.Equal((Visibility.Collapsed, Visibility.Visible), (send.Visibility, ((Button)composer.Template.FindName("Stop", composer)).Visibility));
    });

    [Fact]
    public void TheConversation_FollowsTheEnd_UntilTheUserScrollsUp_AlsoWithTheWheelOverAnAnswer() => ElementScreen.OnUi(async () =>
    {
        ResourceDictionary resources = ElementScreen.LoadResources("Dark");
        var turn = new PadChatTurn("Q", new AnswerPreview("Q", new SynchronousUiDeliveryBus(), _ => { }));
        turn.End(string.Join("\n\n", Enumerable.Repeat("A long answer.", 40)), null);
        var turns = new System.Collections.ObjectModel.ObservableCollection<PadChatTurn> { turn };
        var list = new ChatTurnList { ItemsSource = turns, Style = (Style)resources["ChatTurnListStyle"] };
        Border host = ElementScreen.Host(list);
        host.Resources = resources;
        var size = new Size(300, 300);
        await ElementScreen.ShowAsync(host, size);
        var scroll = (ScrollViewer)list.Template.FindName("Scroll", list);
        Assert.True(scroll.ScrollableHeight > 300);
        Assert.Equal(scroll.ScrollableHeight, scroll.VerticalOffset, 1.0);
        Assert.False(ChatView.GetIsAway(scroll));

        ChatAnswerText answer = Find<ChatAnswerText>(list)!;
        for (int i = 0; i < 3; i++)
        {
            answer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.MouseWheelEvent });
            await ElementScreen.ShowAsync(host, size);
        }

        await ElementScreen.ShowAsync(host, size);
        double before = scroll.VerticalOffset;
        Assert.True(before < scroll.ScrollableHeight - 48);
        Assert.True(ChatView.GetIsAway(scroll));

        turn.End(turn.Text + "\n\nMore.", null);
        await ElementScreen.ShowAsync(host, size);
        Assert.Equal(before, scroll.VerticalOffset);
        ScrollBar.ScrollToBottomCommand.Execute(null, scroll);
        await ElementScreen.ShowAsync(host, size);
        Assert.False(ChatView.GetIsAway(scroll));
    });

    private static T? Find<T>(DependencyObject root)
        where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root)).Select(i => VisualTreeHelper.GetChild(root, i)).Select(c => c as T ?? Find<T>(c)).FirstOrDefault(c => c is not null);
}
