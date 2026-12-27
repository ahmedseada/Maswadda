using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.ClaudeCode;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>"Send this task to Agent…": one row of a task list, from its menu or its icon.</summary>
[Trait("Category", "ClaudeCode")]
public sealed class SendTaskToClaudeCodeTests
{
    private const string Tasks = "[ ] Login page\n  [x] Form\n    [ ] Errors\n  [ ] Tests\n[x] Set up\n[ ] Ship";

    [Theory]
    [InlineData("Login page", "[ ] Login page\n  [x] Form\n    [ ] Errors\n  [ ] Tests")]
    [InlineData("Form", "[x] Form\n  [ ] Errors")] // a sub-task on its own loses the list's indent
    [InlineData("Set up", "[x] Set up")]
    [InlineData("Ship", "[ ] Ship")]
    public async Task Prompt_HasTheTitle_TheTaskAndItsSubTasks_AndNothingElse(string task, string expected)
    {
        await using ElementBoardHarness harness = await OpenAsync("Sprint", Tasks);
        TaskListElementViewModel list = List(harness);

        CardPrompt prompt = CardPrompt.BuildForTask(list, Row(list, task))!;

        Assert.Equal($"From my Maswadda pad (1 task):\n\n## Sprint\n\n{expected}", prompt.Text);
        Assert.Null(prompt.LeftOutText);
        Assert.Equal(Tasks, list.TextContent);
        Assert.Equal(6, list.Rows.Count);
    }

    [Fact]
    public async Task Prompt_UsesTextThatIsTypedButNotSaved_AndKeepsArabic_AndDropsControlCharacters()
    {
        await using ElementBoardHarness harness = await OpenAsync("مهام", "[ ] old\n[ ] other");
        TaskListElementViewModel list = List(harness);
        list.Rows[0].Text = "أصلح الخطأ \u001b[201~\u0003";

        string text = CardPrompt.BuildForTask(list, list.Rows[0])!.Text;

        Assert.StartsWith("From my Maswadda pad (1 task):\n\n## مهام\n\n[ ] أصلح الخطأ", text, StringComparison.Ordinal);
        Assert.DoesNotContain(text, c => char.IsControl(c) && c != '\n');
        Assert.DoesNotContain("201~", text);
        Assert.Equal("[ ] old\n[ ] other", list.TextContent); // building a prompt saves nothing
    }

    [Fact]
    public async Task Action_IsOfferedOnTasksWithText_AndNotOnEmptyTasksOrOtherLists()
    {
        await using ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(
            pad => Item(pad, CanvasItemType.TaskList, "Tasks", "[ ] one\n[ ] two"),
            pad => Item(pad, CanvasItemType.BulletList, "Bullets", "a\nb", 400));
        var sent = new List<CardPrompt>();
        harness.Board.ListRowActionProviders.Add(new SendTaskToClaudeCodeActions((prompt, _, _) => sent.Add(prompt)));
        TaskListElementViewModel list = List(harness);
        var bullets = harness.Board.Items.OfType<BulletListElementViewModel>().Single();

        ActionDescriptor action = Assert.Single(ListRowActions.For(list, list.Rows[1]));
        Assert.Equal((SendTaskToClaudeCodeActions.ActionId, "IconCodeAssistant"), (action.Id, action.IconKey));
        action.TryExecute();
        Assert.EndsWith("[ ] two", Assert.Single(sent).Text, StringComparison.Ordinal);

        list.Rows[1].Text = "  ";
        Assert.Empty(ListRowActions.For(list, list.Rows[1]));
        Assert.Null(CardPrompt.BuildForTask(list, list.Rows[1]));
        Assert.Empty(ListRowActions.For(bullets, bullets.Rows[0]));
        Assert.Empty(ListRowActions.For(list, null));
    }

    [Fact]
    public async Task RowMenu_KeepsTheEditingCommands_AndHasTheTaskAndTheCard()
    {
        await using ElementBoardHarness harness = await OpenAsync("Sprint", "[ ] one\n[ ] two");
        var sent = new List<CardPrompt>();
        harness.Board.ListRowActionProviders.Add(new SendTaskToClaudeCodeActions((prompt, _, _) => sent.Add(prompt)));
        TaskListElementViewModel list = List(harness);
        string[] editor = [], emptyEditor = [], row = [];
        RunSta(() =>
        {
            string[] Build(System.Windows.FrameworkElement element, ListRowViewModel data, bool run = false)
            {
                element.DataContext = data;
                ElementChrome.SetOwner(element, list);
                var menu = new ContextMenu();
                ListRowActions.BuildMenu(menu, element);
                List<MenuItem> items = menu.Items.OfType<MenuItem>().ToList();
                if (run)
                {
                    items.Single(i => (string?)i.Tag == SendTaskToClaudeCodeActions.ActionId).Command!.Execute(null);
                }

                return items.Select(i => i.Tag as string ?? ((System.Windows.Input.RoutedUICommand)i.Command!).Name).ToArray();
            }

            editor = Build(new TextBox(), list.Rows[0], run: true);
            row = Build(new DockPanel(), list.Rows[0]);
            emptyEditor = Build(new TextBox(), new ListRowViewModel(string.Empty));
        });

        Assert.Equal(["Cut", "Copy", "Paste", "SelectAll", SendTaskToClaudeCodeActions.ActionId, "row.card"], editor);
        Assert.Equal([SendTaskToClaudeCodeActions.ActionId, "row.card"], row);
        Assert.Equal(["Cut", "Copy", "Paste", "SelectAll", "row.card"], emptyEditor);
        Assert.EndsWith("[ ] one", Assert.Single(sent).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RowIcon_SendsTheSameTask_AndLeavesTheRowsPaddingAsItWas()
    {
        await using ElementBoardHarness harness = await OpenAsync("Sprint", "[ ] one\n[ ] two");
        var sent = new List<CardPrompt>();
        harness.Board.ListRowActionProviders.Add(new SendTaskToClaudeCodeActions((prompt, _, _) => sent.Add(prompt)));
        TaskListElementViewModel list = List(harness);
        double withMicAndIcon = 0, after = 0;
        RunSta(() =>
        {
            var box = new TextBox { DataContext = list.Rows[1], Padding = new Thickness(3, 2, 3, 2) };
            ElementChrome.SetOwner(box, list);
            VoiceDictation.SetShowMic(box, true);
            ListRowActions.SetIsEnabled(box, true);
            var decorator = new AdornerDecorator { Child = box };
            var window = new Window
            {
                Content = decorator, Width = 300, Height = 60, Opacity = 0, AllowsTransparency = true, WindowStyle = WindowStyle.None,
                ShowActivated = false, ShowInTaskbar = false
            };
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            withMicAndIcon = box.Padding.Right;
            Button icon = AdornerLayer.GetAdornerLayer(box)!.GetAdorners(box)!
                .Select(a => (Button)VisualTreeHelper.GetChild(a, 0))
                .Single(b => b.Visibility == Visibility.Hidden && b.ToolTip is null);
            icon.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            decorator.Child = null; // the row goes away: both buttons give back their room, in whatever order
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            after = box.Padding.Right;
            window.Close();
        });

        Assert.EndsWith("[ ] two", Assert.Single(sent).Text, StringComparison.Ordinal);
        Assert.Equal(47, withMicAndIcon);
        Assert.Equal(3, after);
    }

    [Fact]
    public async Task SendingTheWholeCard_StillSendsEveryTask()
    {
        await using ElementBoardHarness harness = await OpenAsync("Sprint", Tasks);

        Assert.Equal($"From my Maswadda pad (1 card):\n\n## Sprint\n\n{Tasks}", CardPrompt.Build(harness.Board.Items).Text);
    }

    private static async Task<ElementBoardHarness> OpenAsync(string title, string text)
    {
        ElementBoardHarness harness = await ElementBoardHarness.CreateAsync();
        await harness.OpenPadAsync(pad => Item(pad, CanvasItemType.TaskList, title, text));
        return harness;
    }

    private static TaskListElementViewModel List(ElementBoardHarness harness) => harness.Board.Items.OfType<TaskListElementViewModel>().Single();

    private static ListRowViewModel Row(TaskListElementViewModel list, string text) => list.Rows.Single(r => r.Text == text);

    private static CanvasItem Item(Guid pad, CanvasItemType type, string title, string text, double x = 0) =>
        CanvasItem.Create(pad, type, title, CanvasRect.Create(x, 0, 300, 200), StorageMode.VaultManaged, DateTimeOffset.UtcNow, text);

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }
}
