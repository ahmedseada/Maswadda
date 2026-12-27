using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.AppWindows;
using Maswadda.App.Controls;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.AppWindows;

/// <summary>A card or pad in a window of its own is the same card or pad.</summary>
[Collection(PauseTests.Name)]
public sealed class AppWindowTests(ITestOutputHelper output)
{
    /// <summary>Also for types that do not exist yet: nothing here names one.</summary>
    [Fact]
    public void EveryRegisteredType_OpensEditsSavesAndCloses() => AppWindowRig.Run(output, async rig =>
    {
        List<CanvasItemType> opened = [];
        foreach (ElementDefinition definition in ElementRegistry.Default.All)
        {
            CanvasItemViewModel? card = await rig.H.Board.CreateRegisteredElementAsync(definition.Type, new Point(400, 300), new NewCardTests.NoAnswers())
                ?? await rig.H.Board.CreateElementAtAsync(definition.Type, 100, 100, enterEditMode: false);
            Assert.True(card is not null, definition.Type.ToString());
            await card.CommitEditsAsync();
            string? text = (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent;
            AppWindow window = await rig.OpenAsync(card);
            CanvasItemViewModel shown = window.ViewModel.Card!;
            Assert.Equal(card.Id, shown.Id);
            Assert.NotSame(card, shown);
            Assert.Same(card.GetType(), shown.GetType());
            Assert.True(Chrome(window).ActualHeight > 100 && Chrome(window).ActualWidth > 200, $"{definition.Type}: {Chrome(window).RenderSize}");
            Assert.Empty(AppWindowRig.In<SpatialCanvasControl>(window));
            Assert.Equal(card.Title, window.Title);
            Assert.NotNull(window.Icon);
            Assert.Empty(rig.H.Shell.OpenedPaths);

            // Only looked at: nothing is written.
            Assert.Equal(text, (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent);

            window.ViewModel.Board.BeginRenameItemCommand.Execute(shown);
            shown.Title = "Renamed " + definition.Type;
            await ((AsyncRelayCommand<CanvasItemViewModel>)window.ViewModel.Board.CommitRenameItemCommand).ExecuteAsync(shown);
            Assert.Equal(shown.Title, (await rig.H.Items.GetByIdAsync(card.Id))!.Title);
            await AppWindowRig.UntilAsync(() => rig.H.Board.Items.Single(i => i.Id == card.Id).Title == shown.Title, $"{definition.Type}: the pad has the new title");
            await AppWindowRig.CloseAsync(window);
            Assert.NotNull(await rig.H.Items.GetByIdAsync(card.Id));
            opened.Add(definition.Type);
        }

        output.WriteLine($"{opened.Count} types: {string.Join(", ", opened)}");
        Assert.Equal(ElementRegistry.Default.All.Count, opened.Count);
    });

    private static ElementChrome Chrome(AppWindow window) => Assert.Single(AppWindowRig.In<ElementChrome>(window));

    [Fact]
    public void EveryWindow_IsMinimized_ByItsButtonAndByTheTaskbar() => AppWindowRig.Run(output, async rig =>
    {
        List<string> wrong = [];
        AppTarget[] targets = [AppTarget.Card((await rig.NewAsync(CanvasItemType.Environment)).Id), AppTarget.Card((await rig.NewAsync(CanvasItemType.Text, "one")).Id), AppTarget.Pad(rig.Pad.Id)];
        foreach (AppTarget target in targets)
        {
            AppWindow window = await rig.OpenAsync(target);
            IntPtr handle = new WindowInteropHelper(window).Handle;
            Button button = AppWindowRig.In<Button>(window).Single(b => b.Name == "MinimizeButton");
            foreach (double width in new[] { window.ActualWidth, window.MinWidth })
            {
                window.Width = width;
                await HiddenDesktop.SettleAsync();
                Point middle = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                nint where = SendMessage(handle, AskWhatIsAt, 0, (nint)(((int)middle.Y << 16) | ((int)middle.X & 0xFFFF)));
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(200);
                if (where != InTheWindow || !IsIconic(handle))
                {
                    wrong.Add($"{target.Kind} {width} button");
                }

                window.WindowState = WindowState.Normal;
                await HiddenDesktop.SettleAsync();
                SendMessage(handle, SystemCommand, Minimize, 0);
                await Task.Delay(200);
                if (!IsIconic(handle))
                {
                    wrong.Add($"{target.Kind} {width} taskbar");
                }

                window.WindowState = WindowState.Normal;
                await HiddenDesktop.SettleAsync();
            }
        }

        Assert.Empty(wrong);
    });

    [Fact]
    public void AMaximizedWindow_ComesBackMaximized_AfterItWasMinimized_AndNextTime() => AppWindowRig.Run(output, async rig =>
    {
        AppTarget target = AppTarget.Card((await rig.NewAsync(CanvasItemType.Environment)).Id);
        AppWindow window = await rig.OpenAsync(target);
        Button Named(string name) => AppWindowRig.In<Button>(window).Single(b => b.Name == name);
        async Task ClickAsync(string name, WindowState expected)
        {
            Named(name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await AppWindowRig.UntilAsync(() => window.WindowState == expected, $"{name}: {expected}");
        }

        await ClickAsync("MaximizeRestoreButton", WindowState.Maximized);
        await ClickAsync("MaximizeRestoreButton", WindowState.Normal);
        await ClickAsync("MinimizeButton", WindowState.Minimized);
        Assert.True(await rig.Host.OpenAsync(target)); // opening it again brings it back
        await AppWindowRig.UntilAsync(() => window.WindowState == WindowState.Normal, "back as it was");
        await ClickAsync("MaximizeRestoreButton", WindowState.Maximized);
        await ClickAsync("MinimizeButton", WindowState.Minimized);
        Assert.True(await rig.Host.OpenAsync(target));
        await AppWindowRig.UntilAsync(() => window.WindowState == WindowState.Maximized, "back to maximized");

        await ClickAsync("MinimizeButton", WindowState.Minimized);
        await AppWindowRig.CloseAsync(window);
        window = await rig.OpenAsync(target);
        Assert.Equal(WindowState.Maximized, window.WindowState);
    });

    private const int AskWhatIsAt = 0x84;
    private const int InTheWindow = 1; // and not in the part that moves it
    private const int SystemCommand = 0x112;
    private const int Minimize = 0xF020;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr window, int message, nint wParam, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [Fact]
    public void ANote_IsTypedInItsWindow_ShowsOnThePad_AndOneUndoTakesItBackInBoth() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "one");
        AppWindow window = await rig.OpenAsync(card);
        window.Activate();
        await HiddenDesktop.SettleAsync();
        CanvasItemViewModel shown = window.ViewModel.Card!;
        shown.IsEditing = true;
        await HiddenDesktop.SettleAsync();
        var editor = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
        editor.CaretIndex = editor.Text.Length;
        await HiddenDesktop.TypeAsync(window, " two");
        await HiddenDesktop.PressAsync(window, Key.Escape);
        await AppWindowRig.UntilAsync(() => OnPad().TextContent == "one two", "the pad shows what was typed");
        Assert.Equal("one two", (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent);

        await ((AsyncRelayCommand)rig.H.Board.UndoCommand).ExecuteAsync(null);
        await AppWindowRig.UntilAsync(() => OnPad().TextContent == "one" && window.ViewModel.Card!.TextContent == "one", "undone in both");
        await ((AsyncRelayCommand)window.ViewModel.Board.RedoCommand).ExecuteAsync(null);
        await AppWindowRig.UntilAsync(() => OnPad().TextContent == "one two" && window.ViewModel.Card!.TextContent == "one two", "done again in both");

        CanvasItemViewModel OnPad() => rig.H.Board.Items.Single(i => i.Id == card.Id);
    });

    [Fact]
    public void WhatIsTypedOnThePad_IsSavedBeforeTheWindowGoesOn_SoNeitherWritesOverTheOther() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "start");
        AppWindow window = await rig.OpenAsync(card);
        CanvasItemViewModel onPad = rig.H.Board.Items.Single(i => i.Id == card.Id);
        onPad.IsEditing = true;
        onPad.TextContent = "typed on the pad";
        await rig.Host.OnActivatedAsync(window.ViewModel.Board);
        Assert.Equal("typed on the pad", window.ViewModel.Card!.TextContent);

        CanvasItemViewModel shown = window.ViewModel.Card!;
        shown.IsEditing = true;
        shown.TextContent += ", then in the window";
        await rig.Host.OnActivatedAsync(rig.H.Board);
        Assert.Equal("typed on the pad, then in the window", rig.H.Board.Items.Single(i => i.Id == card.Id).TextContent);
        Assert.Equal("typed on the pad, then in the window", (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent);
    });

    [Fact]
    public void AHookThatWritesToACard_FirstSavesWhatIsTypedInItsWindow() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "old");
        AppWindow window = await rig.OpenAsync(card);
        window.ViewModel.Card!.IsEditing = true;
        window.ViewModel.Card!.TextContent = "typed in the window";
        var hooks = new AutomationWindow(rig.H.Board, rig.H.Bus, rig.Notifications, () => rig.Host.Windows.Select(w => w.ViewModel.Board));
        await hooks.CommitEditsAsync(rig.Pad.Id, card.Id);
        Assert.Equal("typed in the window", (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent);
    });

    /// <summary>A chat's answer, an alert or a guest is saved without a step of the history.</summary>
    [Fact]
    public void WhatIsSavedPastTheHistory_ShowsInBothWindows() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "old");
        AppWindow window = await rig.OpenAsync(card);
        await Task.Delay(600);
        CanvasItem stored = (await rig.H.Items.GetByIdAsync(card.Id))!;
        stored.UpdateText("from elsewhere", stored.UpdatedAt.AddSeconds(1));
        await rig.H.Items.SaveAsync(stored);
        await AppWindowRig.UntilAsync(() => window.ViewModel.Card!.TextContent == "from elsewhere" && rig.H.Board.Items.Single(i => i.Id == card.Id).TextContent == "from elsewhere", "both follow");
    });

    /// <summary>The answer belongs to the card: it is written in every window, and goes on when the asking one closes.</summary>
    [Fact]
    public void AChat_AnswersInBothWindows_AlsoWhenTheAskingOneCloses() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Chat);
        AppWindow window = await rig.OpenAsync(card);
        var onPad = (ChatElementViewModel)rig.H.Board.Items.Single(i => i.Id == card.Id);
        var shown = (ChatElementViewModel)window.ViewModel.Card!;
        shown.Draft = "Hello?";
        shown.SendCommand.Execute(null);
        await AppWindowRig.UntilAsync(() => onPad.IsAnswering && onPad.Turns.LastOrDefault()?.ShownText == "Half", "the pad shows the answer that is being written");
        Assert.Equal("Half", shown.Turns[^1].ShownText);
        await AppWindowRig.CloseAsync(window);
        rig.Chat.Rest.SetResult("The whole answer");
        await AppWindowRig.UntilAsync(() => !onPad.IsAnswering && onPad.Turns[^1].ShownText == "The whole answer", "it goes on without the window");
        AppWindow again = await rig.OpenAsync(card);
        Assert.Equal("The whole answer", ((ChatElementViewModel)again.ViewModel.Card!).Turns.Single().ShownText);
    });

    /// <summary>Opening a window runs nothing; a run is the card's, so both windows show it and either stops it.</summary>
    [Fact]
    public void ACommand_RunsOnlyByAClick_AndBothWindowsShowTheRun() => AppWindowRig.Run(output, async rig =>
    {
        string folder = rig.NewFolder("work");
        await rig.H.Board.SetProjectFolderAsync(rig.Pad.Id, folder);
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Command);
        var onPad = (CommandElementViewModel)rig.H.Board.Items.Single(i => i.Id == card.Id);
        onPad.CommandText = "echo x>> ran.txt& echo hello& ping -n 30 127.0.0.1 >nul";
        await onPad.CommitEditsAsync();
        AppWindow window = await rig.OpenAsync(card);
        var shown = (CommandElementViewModel)window.ViewModel.Card!;
        await Task.Delay(500);
        Assert.False(File.Exists(Path.Combine(folder, "ran.txt")));
        Assert.False(shown.HasRun || onPad.HasRun);

        Task running = ((AsyncRelayCommand)shown.RunCommand).ExecuteAsync(null);
        await AppWindowRig.UntilAsync(() => shown.HasRun || window.ViewModel.Dialog.IsOpen, "it runs or asks");
        if (window.ViewModel.Dialog.IsOpen)
        {
            Assert.False(File.Exists(Path.Combine(folder, "ran.txt"))); // its question is asked in this window
            window.ViewModel.Dialog.ConfirmCommand.Execute(null);
        }

        await AppWindowRig.UntilAsync(() => shown.IsRunning && onPad.IsRunning && onPad.Lines.Any(l => l.Text == "hello") && shown.Lines.Any(l => l.Text == "hello"), "both show the run");
        onPad.StopCommand.Execute(null);
        await AppWindowRig.UntilAsync(() => !shown.IsRunning && !onPad.IsRunning, "stopped in both");
        await running;
        Assert.Equal("x", (await File.ReadAllTextAsync(Path.Combine(folder, "ran.txt"))).Trim());
    });

    [Fact]
    public void AWindowStaysLive_WhenThePadIsNotOpenInTheFullWindow() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "here");
        Board other = rig.Second;
        int told = 0;
        rig.Host.OpenPadsChanged += (_, _) => told++;
        AppWindow window = await rig.OpenAsync(card);
        await rig.H.Main.ShowPadAsync(other.Id);
        Assert.Equal((1, rig.Pad.Id), (told, Assert.Single(rig.Host.OpenPads))); // Event cards of this pad go on
        CanvasItemViewModel shown = window.ViewModel.Card!;
        shown.IsEditing = true;
        shown.TextContent = "still works";
        await window.ViewModel.Board.CommitAllEditsAsync();
        Assert.Equal("still works", (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent);
        await ((AsyncRelayCommand)window.ViewModel.Board.UndoCommand).ExecuteAsync(null);
        Assert.Equal("here", (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent);
        Assert.Equal(other.Id, rig.H.Board.ActiveBoard!.Id);
        Assert.Empty(rig.H.Board.Items);
    });

    [Fact]
    public void ADeletedCard_SaysSo_ComesBackWithUndo_AndOtherwiseItsWindowCloses() => AppWindowRig.Run(output, async rig =>
    {
        rig.Host.ReadingTime = TimeSpan.FromSeconds(1.5);
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "gone soon");
        AppWindow window = await rig.OpenAsync(card);
        await DeleteAsync();
        await AppWindowRig.UntilAsync(() => window.ViewModel.Notice is not null, "the window says it");
        Assert.Null(window.ViewModel.Card);
        await ((AsyncRelayCommand)rig.H.Board.UndoCommand).ExecuteAsync(null);
        await AppWindowRig.UntilAsync(() => window.ViewModel is { Notice: null, Card: not null }, "it is back");
        await Task.Delay(1800);
        Assert.Contains(window, rig.Host.Windows);

        await DeleteAsync();
        await AppWindowRig.UntilAsync(() => rig.Host.Windows.Count == 0, "the window closes");

        async Task DeleteAsync()
        {
            rig.H.Board.SelectItem(rig.H.Board.Items.Single(i => i.Id == card.Id), additive: false);
            await ((AsyncRelayCommand)rig.H.Board.DeleteSelectedCommand).ExecuteAsync(null);
        }
    });

    [Fact]
    public void ADeletedPad_ClosesItsWindows_AndDeletesTheirStartupShortcut() => AppWindowRig.Run(output, async rig =>
    {
        rig.Host.ReadingTime = TimeSpan.FromMilliseconds(200);
        Board pad = rig.Second;
        await rig.H.Main.ShowPadAsync(pad.Id);
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "on it");
        AppWindow ofPad = await rig.OpenAsync(AppTarget.Pad(pad.Id));
        await rig.OpenAsync(card);
        await AppWindowRig.RunAsync(AppWindowRig.Entry(ofPad.ViewModel.Menu(), "Start with Windows"));
        Assert.Single(Directory.GetFiles(rig.Startup));
        await rig.H.Main.ShowPadAsync(rig.Pad.Id);
        await rig.H.Workspace.DeleteBoardAsync(pad.Id);
        await AppWindowRig.UntilAsync(() => rig.Host.Windows.Count == 0, "both close");
        Assert.Empty(Directory.GetFiles(rig.Startup));
        Assert.False(await rig.Host.OpenAsync(AppTarget.Pad(pad.Id)));
        Assert.False(await rig.Host.OpenAsync(AppTarget.Card(card.Id)));
        Assert.Empty(rig.Host.Windows);
    });

    [Fact]
    public void APad_ShowsItsCanvas_TheToolbarOnlyOnRequest_AndANewCardShowsInBoth() => AppWindowRig.Run(output, async rig =>
    {
        await rig.NewAsync(CanvasItemType.Text, "a card");
        AppWindow window = await rig.OpenAsync(AppTarget.Pad(rig.Pad.Id));
        Assert.Equal("Home", window.Title);
        Assert.Single(AppWindowRig.In<SpatialCanvasControl>(window));
        Assert.Empty(AppWindowRig.In<ElementsBar>(window));
        await AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Insert Toolbar"));
        await HiddenDesktop.SettleAsync();
        Assert.True(AppWindowRig.In<ElementsBar>(window).Single().IsVisible);
        await ((AsyncRelayCommand<ElementDefinition>)window.ViewModel.CreateElementCommand).ExecuteAsync(ElementRegistry.Default.Get(CanvasItemType.TaskList));
        Assert.Equal(2, window.ViewModel.Board.Items.Count);
        await AppWindowRig.UntilAsync(() => rig.H.Board.Items.Count == 2, "the pad has the new card");
        CanvasItemViewModel moved = rig.H.Board.Items.First();
        Assert.False(rig.H.Board.HasSelection); // what is selected is each window's own
        await rig.H.Board.CommitAllEditsAsync();
        Assert.Contains(window.ViewModel.Board.Items, i => i.Id == moved.Id);
    });

    [Fact]
    public void OpeningTwice_BringsTheSameWindow_AndClosingTheLastOneEndsAnAppOnlyStart() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "x");
        bool[] done = await Task.WhenAll(rig.Host.OpenAsync(AppTarget.Card(card.Id)), rig.Host.OpenAsync(AppTarget.Card(card.Id)));
        Assert.All(done, Assert.True);
        AppWindow window = Assert.Single(rig.Host.Windows);
        await AppWindowRig.CloseAsync(window);
        Assert.Equal(0, rig.Full.Ended);

        rig.Full.IsOpen = false;
        AppWindow first = await rig.OpenAsync(card);
        AppWindow second = await rig.OpenAsync(AppTarget.Pad(rig.Pad.Id));
        Assert.True(rig.Host.GoesOnWithoutFullWindow);
        await AppWindowRig.CloseAsync(first);
        Assert.Equal(0, rig.Full.Ended);
        await AppWindowRig.CloseAsync(second);
        Assert.Equal(1, rig.Full.Ended);
    });

    [Fact]
    public void ATerminalTabThatACardOpens_IsSeen_WhenTheFullWindowIsClosed() => AppWindowRig.Run(output, async rig =>
    {
        rig.Terminals.CreateSession();
        Assert.Equal(0, rig.Full.Shown); // no card is open as an app
        await rig.OpenAsync(await rig.NewAsync(CanvasItemType.Text, "x"));
        rig.Full.IsOpen = false;
        rig.Terminals.Close(rig.Terminals.Sessions[0]);
        Assert.Equal(0, rig.Full.Shown);
        rig.Terminals.CreateSession();
        Assert.Equal(1, rig.Full.Shown);
        Assert.True(rig.Full.IsOpen);
    });

    [Fact]
    public void ASecondStart_OpensTheCard_OrTheFullWindowWhenItIsGoneOrClosed() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "x");
        Assert.True(await Task.Run(() => rig.Host.TakeWishAsync(AppTarget.Card(card.Id))));
        Assert.Single(rig.Host.Windows);
        Assert.Equal(0, rig.Full.Shown);
        Assert.True(await Task.Run(() => rig.Host.TakeWishAsync(AppTarget.Card(Guid.NewGuid()))));
        Assert.Single(rig.Host.Windows);
        Assert.Equal(1, rig.Full.Shown);

        // The full window is open: a second copy starts as before. It was closed: it comes back.
        Assert.False(await Task.Run(() => rig.Host.TakeWishAsync(null)));
        rig.Full.IsOpen = false;
        Assert.True(await Task.Run(() => rig.Host.TakeWishAsync(null)));
        Assert.True(rig.Full.IsOpen);
    });

    [Fact]
    public void NameIconOnTopAndPlace_AreKept_AndTheTaskbarKnowsTheWindow() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Timer, title: "Tea");
        AppWindow window = await rig.OpenAsync(card);
        await AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Always on Top"));
        Task naming = AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Name…"));
        Assert.True(window.ViewModel.Dialog.IsOpen);
        window.ViewModel.Dialog.PromptText = "Kitchen";
        window.ViewModel.Dialog.ConfirmCommand.Execute(null);
        await naming;
        await window.IdentityApplied;
        Assert.True(window.Topmost);
        Assert.Equal("Kitchen", window.Title);
        Assert.Equal("Tea", (await rig.H.Items.GetByIdAsync(card.Id))!.Title);
        Assert.Equal($"Maswadda.Card.{card.Id:N}", TaskbarIdentity.IdOf(new WindowInteropHelper(window).Handle));
        (window.Left, window.Top, window.Width, window.Height) = (60, 50, 410, 333);
        await HiddenDesktop.SettleAsync();
        await AppWindowRig.CloseAsync(window);

        AppWindow again = await rig.OpenAsync(card);
        Assert.Equal(("Kitchen", true), (again.Title, again.Topmost));
        Assert.All([again.Left - 60, again.Top - 50, again.Width - 410, again.Height - 333], d => Assert.InRange(d, -1, 1)); // whole pixels of the screen
        await AppWindowRig.CloseAsync(again);

        // Its screen is gone: it opens where it can be seen.
        AppWindowSettings kept = await rig.Host.Settings.OfAsync(AppTarget.Card(card.Id));
        await rig.Host.Settings.SaveAsync(AppTarget.Card(card.Id), kept with { Place = new AppWindowPlace(-30000, 200, 400, 300, false) });
        AppWindow seen = await rig.OpenAsync(card);
        Assert.InRange(seen.Left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth);
    });

    [Fact]
    public void PinOnTop_OpensTheCardOverAllWindows_AndItCanBeSeeThrough() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "Remember the milk");
        ActionDescriptor pin = card.GetActions(rig.H.Board.CreateActionContext(), ActionPlacement.ContextMenu).Single(a => a.Label == "Pin on Top");
        await ((AsyncRelayCommand)pin.Command!).ExecuteAsync(null);
        AppWindow window = Assert.Single(rig.Host.Windows);
        IntPtr handle = new WindowInteropHelper(window).Handle;
        Assert.True(window.Topmost);
        Assert.Equal(1, SeeThrough.Of(handle));
        Assert.DoesNotContain(window.ViewModel.Card!.GetActions(window.ViewModel.Board.CreateActionContext(), ActionPlacement.ContextMenu), a => a.Label == "Pin on Top");

        await AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "See-through", "30 %"));
        Assert.Equal(0.7, SeeThrough.Of(handle), 0.01);
        Assert.True(AppWindowRig.Entry(window.ViewModel.Menu(), "See-through", "30 %").IsChecked);
        await AppWindowRig.CloseAsync(window);
        Assert.Equal("Remember the milk", (await rig.H.Items.GetByIdAsync(card.Id))!.TextContent); // the card stays

        AppWindow again = await rig.OpenAsync(card);
        handle = new WindowInteropHelper(again).Handle;
        Assert.True(again.Topmost);
        Assert.Equal(0.7, SeeThrough.Of(handle), 0.01);
        await AppWindowRig.RunAsync(AppWindowRig.Entry(again.ViewModel.Menu(), "See-through", "Off"));
        Assert.Equal(1, SeeThrough.Of(handle));

        // A window that is open already is only put on top; what was stored by an older Maswadda or by hand can't hide it.
        await AppWindowRig.RunAsync(AppWindowRig.Entry(again.ViewModel.Menu(), "Always on Top"));
        Assert.False(again.Topmost);
        Assert.True(await rig.Host.PinAsync(AppTarget.Card(card.Id)));
        Assert.True(again.Topmost);
        Assert.Single(rig.Host.Windows);
        await AppWindowRig.CloseAsync(again);
        AppWindowSettings kept = await rig.Host.Settings.OfAsync(AppTarget.Card(card.Id));
        await rig.Host.Settings.SaveAsync(AppTarget.Card(card.Id), kept with { Opacity = 0 });
        Assert.Equal(1, (await rig.OpenAsync(card)).ViewModel.Opacity);
    });

    [Fact]
    public void TheIcon_IsTheCards_AnEmojiOrAPicture() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Timer);
        AppTarget target = AppTarget.Card(card.Id);
        AppWindow window = await rig.OpenAsync(card);
        byte[] own = Pixels(window.Icon);
        Task choosing = AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Icon", "Emoji…"));
        window.ViewModel.Dialog.PromptText = "tea \u2615 please";
        window.ViewModel.Dialog.ConfirmCommand.Execute(null);
        await choosing;
        Assert.True(AppWindowRig.Entry(window.ViewModel.Menu(), "Icon", "Emoji…").IsChecked);
        Assert.NotEqual(own, Pixels(window.Icon));
        await AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Icon", "The Card's Icon"));
        Assert.Equal(own, Pixels(window.Icon));
        await AppWindowRig.CloseAsync(window);

        string file = Path.Combine(rig.NewFolder("pictures"), "red.png");
        var red = new WriteableBitmap(300, 200, 96, 96, PixelFormats.Bgra32, null);
        red.WritePixels(new Int32Rect(0, 0, 300, 200), Enumerable.Repeat(unchecked((int)0xFFFF0000), 300 * 200).ToArray(), 1200, 0);
        using (FileStream stream = File.Create(file))
        {
            new PngBitmapEncoder { Frames = { BitmapFrame.Create(red) } }.Save(stream);
        }

        await rig.Host.Icons.KeepPictureAsync(target, file);
        File.Delete(file); // it is kept, so the user can move the original
        await rig.Host.Settings.SaveAsync(target, new AppWindowSettings { Icon = AppIconKind.Picture });
        AppWindow again = await rig.OpenAsync(card);
        byte[] shown = Pixels(again.Icon);
        int middle = (shown.Length / 2) + (((BitmapSource)again.Icon).PixelWidth * 2);
        Assert.Equal([0, 0, 255, 255], shown[middle..(middle + 4)]);

        await File.WriteAllTextAsync(file, "no picture");
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Host.Icons.KeepPictureAsync(target, file));

        static byte[] Pixels(ImageSource icon)
        {
            var picture = new FormatConvertedBitmap((BitmapSource)icon, PixelFormats.Bgra32, null, 0);
            byte[] bytes = new byte[picture.PixelWidth * picture.PixelHeight * 4];
            picture.CopyPixels(bytes, picture.PixelWidth * 4, 0);
            return bytes;
        }
    });

    [Fact]
    public void Shortcuts_NameTheProgramAndTheCard_AndNothingElse() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "secret words", title: "a/b: \"c\" & calc.exe");
        AppWindow window = await rig.OpenAsync(card);
        for (int i = 0; i < 2; i++)
        {
            await AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Create Desktop Shortcut"));
        }

        string file = Assert.Single(Directory.GetFiles(rig.Desktop)); // made again, not a second one
        Assert.Equal($"--app card:{card.Id:D}", AppShortcuts.ArgumentsOf(file));
        Assert.DoesNotContain("secret", System.Text.Encoding.Unicode.GetString(await File.ReadAllBytesAsync(file)), StringComparison.Ordinal);

        Assert.False(AppWindowRig.Entry(window.ViewModel.Menu(), "Start with Windows").IsChecked);
        await AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Start with Windows"));
        Assert.True(AppWindowRig.Entry(window.ViewModel.Menu(), "Start with Windows").IsChecked);
        Assert.Single(Directory.GetFiles(rig.Startup));
        await AppWindowRig.RunAsync(AppWindowRig.Entry(window.ViewModel.Menu(), "Start with Windows"));
        Assert.Empty(Directory.GetFiles(rig.Startup));
    });

    [Fact]
    public void TheMenus_OfferIt_AndACardsWindowLeavesOutWhatIsForThePad() => AppWindowRig.Run(output, async rig =>
    {
        CanvasItemViewModel card = await rig.NewAsync(CanvasItemType.Text, "x");
        rig.H.Board.SelectItem(card, additive: false);
        ActionDescriptor deploy = card.GetActions(rig.H.Board.CreateActionContext(), ActionPlacement.ContextMenu).Single(a => a.Label == "Deploy");
        ActionDescriptor open = deploy.ResolveChildren()[0];
        Assert.Equal(["Open as App", "Export as App…"], deploy.ResolveChildren().Select(a => a.Label));
        await ((AsyncRelayCommand)open.Command!).ExecuteAsync(null);
        AppWindow window = Assert.Single(rig.Host.Windows);
        IReadOnlyList<ActionDescriptor> inWindow = window.ViewModel.Card!.GetActions(window.ViewModel.Board.CreateActionContext(), ActionPlacement.ContextMenu);
        Assert.DoesNotContain(inWindow, a => a.Id is "card.fold" or "card.connect" or "card.front" or "card.back" || a.Label == "Deploy");
        Assert.NotEmpty(inWindow);
        Assert.Contains(rig.H.Main.CommandEntryProviders.SelectMany(p => p()), e => e.Title.Contains("open this pad as an app", StringComparison.Ordinal));
        SidebarAction tab = AppWindowRig.Entry(rig.H.Main.GetTabMenu(rig.H.Main.OpenPads.First()), "Deploy", "Open as App");
        tab.Command!.Execute(null);
        await AppWindowRig.UntilAsync(() => rig.Host.Windows.Count == 2, "the pad opens");
    });

    /// <summary>What runs, watches or keeps sign-ins is made once for the whole app, however many windows are open.</summary>
    [Fact]
    public void AWindow_HasOnlyItsViewOfItsOwn_EverythingElseIsTheApps()
    {
        var asked = new Asked();
        using var window = new AppWindowServices(asked);
        Type[] services =
        [
            .. typeof(ElementRegistry).Assembly.GetTypes().Concat(typeof(Maswadda.Application.Services.BoardWorkspaceService).Assembly.GetTypes())
                .Where(t => (t.IsClass || t.IsInterface) && t is { IsPublic: true, ContainsGenericParameters: false } && !(t.IsAbstract && t.IsSealed))
        ];
        HashSet<string> own =
        [
            "DialogViewModel", "IDialogService", "ICanvasChangeHistory", "ICardGraphRewriter", "ElementTools", "QuickPreviewViewModel", "BoardViewModel", "GiphyPickerLauncher",
            "GiphyPickerViewModel", "RelatedCardsViewModel", "AskTextViewModel"
        ];
        foreach (Type service in services.Where(t => !own.Contains(t.Name)))
        {
            asked.Last = null;
            Assert.Null(window.GetService(service));
            Assert.Same(service, asked.Last);
        }

        Assert.True(services.Length > 500);
    }

    private sealed class Asked : IServiceProvider
    {
        public Type? Last { get; set; }

        public object? GetService(Type serviceType)
        {
            Last = serviceType;
            return null;
        }
    }

    [Fact]
    public void TwentyWindows_OpenAndStayInStep_WithoutPauses() => AppWindowRig.Run(output, async rig =>
    {
        ElementDefinition[] types = [.. ElementRegistry.Default.All.Where(d => d.Type is CanvasItemType.Text or CanvasItemType.TaskList or CanvasItemType.Timer or CanvasItemType.Calc or CanvasItemType.Table)];
        List<CanvasItemViewModel> cards = [];
        for (int i = 0; i < 20; i++)
        {
            cards.Add(await rig.NewAsync(types[i % types.Length].Type, title: $"Card {i}"));
        }

        await rig.OpenAsync(cards[0]); // the first reading of styles is not the window's
        List<double> opening = [];
        foreach (CanvasItemViewModel card in cards.Skip(1))
        {
            opening.Add((await UiPause.LongestAsync(async () => await rig.OpenAsync(card))).TotalMilliseconds);
        }

        Assert.Equal(20, rig.Host.Windows.Count);
        CanvasItemViewModel note = rig.Host.Windows.First(w => w.ViewModel.Card!.ItemType == CanvasItemType.Text).ViewModel.Card!;
        BoardViewModel board = rig.Host.Windows.First(w => w.ViewModel.Card == note).ViewModel.Board;
        TimeSpan editing = await UiPause.LongestAsync(async () =>
        {
            note.IsEditing = true;
            note.TextContent = "seen by all";
            await board.CommitAllEditsAsync();
            await Task.Delay(1500);
        });
        Assert.All(rig.Host.Windows, w => Assert.Equal("seen by all", w.ViewModel.Board.Items.Single(i => i.Id == note.Id).TextContent));
        TimeSpan resting = await UiPause.LongestAsync(() => Task.Delay(1500));
        output.WriteLine($"opening, longest pause each: {string.Join(" ", opening.Select(o => o.ToString("0")))} ms; a change in 20 windows {editing.TotalMilliseconds:0} ms; resting {resting.TotalMilliseconds:0} ms");
        Assert.All(opening, o => Assert.InRange(o, 0, UiPause.Allowed.TotalMilliseconds));
        Assert.True(editing < UiPause.Allowed && resting < UiPause.Allowed, $"{editing} {resting}");
    });

    [Fact]
    public void Pictures() => AppWindowRig.Run(output, async rig =>
    {
        foreach (string theme in (string[])["Light", "Dark"])
        {
            rig.H.Board.SelectAllCommand.Execute(null);
            await ((AsyncRelayCommand)rig.H.Board.DeleteSelectedCommand).ExecuteAsync(null);
            rig.Theme = theme;
            (CanvasItemType Type, string Title, string? Text)[] cards =
            [
                (CanvasItemType.Timer, "Tea", null), (CanvasItemType.Calc, "Trip costs", "hotel = 3 * 80\nfood = 45\nhotel + food"),
                (CanvasItemType.Chat, "Ask", null), (CanvasItemType.TaskList, "Today", "[x] Water the plants\n[ ] Call the bank\n[ ] Pack the bag"),
                (CanvasItemType.TaskList, "مهام اليوم", "[x] سقي النباتات\n[ ] الاتصال بالبنك\n[ ] تجهيز الحقيبة")
            ];
            double x = 20;
            foreach ((CanvasItemType type, string title, string? text) in cards)
            {
                CanvasItemViewModel card = await rig.NewAsync(type, text, title, x);
                x += card.Width + 24;
                if (title[0] > 'z')
                {
                    card.ApplyDirectionFromText(title);
                    await card.CommitEditsAsync();
                }

                await SaveAsync(await rig.OpenAsync(card), $"app-{type}{(title[0] > 'z' ? "-ar" : "")}-{theme}");
            }

            await SaveAsync(await rig.OpenAsync(AppTarget.Pad(rig.Pad.Id)), $"app-Pad-{theme}");
            foreach (AppWindow window in rig.Host.Windows.ToList())
            {
                await AppWindowRig.CloseAsync(window);
            }
        }

        static async Task SaveAsync(AppWindow window, string name)
        {
            await Task.Delay(150);
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)window.Content, name, 1.5);
        }
    });
}
