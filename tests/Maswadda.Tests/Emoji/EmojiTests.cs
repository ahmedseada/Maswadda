using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Emoji;
using Maswadda.App.PadChat;
using Maswadda.App.Variables;
using Maswadda.App.ViewModels;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Elements;
using Maswadda.Tests.Terminal;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Emoji;

/// <summary>Coloured emoji. With MASWADDA_TEST_PICTURES set to a folder, what is drawn is also saved there to look at.</summary>
public sealed class EmojiTests : IDisposable
{
    private const string Face = "\U0001F600";
    private const string Family = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";
    private const string Thumb = "\U0001F44D\U0001F3FD";
    private const string Heart = "\u2764\uFE0F";
    private const string Rocket = "\U0001F680";

    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaEmoji_").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(Face, true)]
    [InlineData(Family, true)]
    [InlineData(Thumb, true)]
    [InlineData(Heart, true)]
    [InlineData("\u2764\u200D\U0001F525", true)]                 // heart on fire without its selector
    [InlineData("\U0001F9D1\U0001F3FF\u200D\u2695\uFE0F", true)] // health worker with a skin tone
    [InlineData("\u261D\U0001F3FD", true)]                       // a text-style hand with a skin tone
    [InlineData("1\uFE0F\u20E3", true)]                          // keycap
    [InlineData("\U0001F3F3\uFE0F\u200D\U0001F308", true)]       // rainbow flag
    [InlineData("\u2705", true)]
    [InlineData("\u2B50", true)]
    [InlineData("\u231A", true)]
    [InlineData("\u00A9\uFE0F", true)]
    [InlineData("\U0001F1EA\U0001F1EC", false)]                  // country flags: Windows shows their letters
    [InlineData("\u2713", false)]
    [InlineData("\u00A9", false)]
    [InlineData("\u2764", false)]
    [InlineData("\u2600\uFE0E", false)]                          // text asked for
    [InlineData("\U0001F600\uFE0E", false)]
    [InlineData("1", false)]
    [InlineData("1\uFE0F", false)]
    [InlineData("\u2192", false)]
    [InlineData("\uD83D", false)]                                // half of one
    [InlineData("م", false)]
    [InlineData("", false)]
    public void WhatIsAnEmoji(string character, bool expected)
    {
        Assert.Equal(expected, EmojiRules.IsEmoji(character));
        Assert.Equal(expected, EmojiRules.HasEmoji(character));
    }

    [Theory]
    [InlineData("plain text, نص عادي, 1 → 2 ✓", null)]
    [InlineData("a" + Face + "b", "a|*" + Face + "|b")]
    [InlineData(Family + Thumb, "*" + Family + "|*" + Thumb)]
    [InlineData("مرحبا " + Face + " بكم\n" + Heart, "مرحبا |*" + Face + "| بكم\n|*" + Heart)]
    public void Split_KeepsEveryLetter(string text, string? expected)
    {
        IReadOnlyList<EmojiPiece>? pieces = EmojiRules.Split(text);
        Assert.Equal(expected, pieces is null ? null : string.Join('|', pieces.Select(p => (p.IsEmoji ? "*" : "") + p.Text)));
        Assert.True(pieces is null || string.Concat(pieces.Select(p => p.Text)) == text);
    }

    [Fact]
    public void PlainText_IsTheBlocksText_AndNothingElse() => ElementScreen.OnUi(() =>
    {
        var block = new TextBlock();
        EmojiText.SetText(block, "one");
        Assert.Equal("one", block.Text);
        Assert.Equal(DependencyProperty.UnsetValue, block.ReadLocalValue(AutomationProperties.NameProperty));

        EmojiText.SetText(block, $"one {Face}");
        Assert.Equal([Face], In<EmojiPicture>(block).Select(p => p.Emoji));
        Assert.Equal($"one {Face}", AutomationProperties.GetName(block));

        foreach (string? next in new[] { "", $"two {Face}", "two", null })
        {
            EmojiText.SetText(block, next);
            Assert.Equal(next?.Contains(Face, StringComparison.Ordinal) == true ? 1 : 0, In<EmojiPicture>(block).Count());
            Assert.Equal(string.IsNullOrEmpty(next) ? 0 : 1, block.Inlines.Count);
            Assert.Equal(next?.Contains(Face, StringComparison.Ordinal) == true ? next : "", AutomationProperties.GetName(block));
        }

        return Task.CompletedTask;
    });

    /// <summary>The line stays as high and the text stays where it is, whatever the font, size and direction.</summary>
    [Theory]
    [InlineData("Segoe UI", 13, FlowDirection.LeftToRight)]
    [InlineData("Segoe UI", 40, FlowDirection.LeftToRight)]
    [InlineData("Consolas", 14, FlowDirection.LeftToRight)]
    [InlineData("Georgia", 22, FlowDirection.LeftToRight)]
    [InlineData("Segoe UI", 18, FlowDirection.RightToLeft)]
    public void TheEmoji_HasTheSizeAndTheBaselineOfTheText(string font, double size, FlowDirection direction) => ElementScreen.OnUi(async () =>
    {
        EmojiPictures.Reset();
        string words = direction == FlowDirection.RightToLeft ? "مرحبا" : "Hxg";
        TextBlock plain = Block(words), mixed = Block($"{words} {Face}"), alone = Block(Rocket);
        var stage = new StackPanel { Children = { plain, mixed, alone }, Background = Brushes.White };
        await Settle(stage, new Size(300, 240));

        Assert.InRange(mixed.ActualHeight, plain.ActualHeight - 1, plain.ActualHeight + 1);
        Assert.InRange(alone.ActualHeight, plain.ActualHeight - 1, plain.ActualHeight + 1);
        Assert.InRange(mixed.BaselineOffset, plain.BaselineOffset - 1, plain.BaselineOffset + 1);
        EmojiPicture picture = Assert.Single(In<EmojiPicture>(mixed));
        Assert.True(picture.IsInColour);
        Rect ink = Coloured(Pixels(stage, new Size(300, 240)), 300, mixed.TranslatePoint(default, stage).Y, alone.TranslatePoint(default, stage).Y);
        Assert.InRange(ink.Width, size * 0.85, size * 1.4);
        Assert.InRange(ink.Height, size * 0.85, size * 1.4);

        // From a little under the baseline up, as the letters; and beside the word on the side the text goes to.
        double baseline = mixed.TranslatePoint(new Point(0, mixed.BaselineOffset), stage).Y;
        Assert.InRange(ink.Bottom - baseline, 0, size * 0.35);
        double word = plain.DesiredSize.Width;
        Assert.True(direction == FlowDirection.RightToLeft ? ink.Right <= 300 - word : ink.Left >= word, $"{ink}, word {word}");

        TextBlock Block(string text)
        {
            var block = new TextBlock { FontFamily = new FontFamily(font), FontSize = size, FlowDirection = direction };
            EmojiText.SetText(block, text);
            return block;
        }
    });

    /// <summary>What keeps a long text from holding up the app: few pictures, none made for a hidden text, and none that disturbs the text it left.</summary>
    [Fact]
    public void ALongText_StaysCheap() => HiddenDesktop.Run(async () =>
    {
        EmojiPictures.Reset();
        string text = string.Concat(Enumerable.Repeat($"word {Face} ", 300));
        var block = new TextBlock { FontSize = 20, TextWrapping = TextWrapping.Wrap };
        var window = new Window { Content = block, Width = 400, Height = 400 };
        window.Show();
        await HiddenDesktop.SettleAsync();
        EmojiText.SetText(block, text);
        await HiddenDesktop.SettleAsync();
        List<EmojiPicture> pictures = [.. In<EmojiPicture>(block)];
        Assert.Equal(200, pictures.Count);
        Assert.Equal(text, AutomationProperties.GetName(block));

        block.Visibility = Visibility.Collapsed;
        EmojiText.SetText(block, $"other {Face}");
        Assert.Equal(200, In<EmojiPicture>(block).Count()); // nobody sees it
        Size size = pictures[0].DesiredSize;
        block.Visibility = Visibility.Visible;
        Assert.NotSame(pictures[0], Assert.Single(In<EmojiPicture>(block)));
        await HiddenDesktop.SettleAsync();
        pictures[0].InvalidateMeasure();
        pictures[0].Measure(new Size(1000, 1000));
        Assert.Equal(size, pictures[0].DesiredSize); // another size would lay out the text it left again

        block.Visibility = Visibility.Collapsed;
        EmojiText.SetText(block, $"never shown {Rocket}");
        EmojiText.SetText(block, "plain");
        block.Visibility = Visibility.Visible;
        Assert.Equal("plain", block.Text);
        window.Close();
    });

    /// <summary>A picture is not mirrored in right-to-left text: the mirrored one would differ.</summary>
    [Fact]
    public void RightToLeft_DoesNotMirrorThePicture() => ElementScreen.OnUi(async () =>
    {
        EmojiPictures.Reset();
        int[][] halves = new int[2][];
        foreach (FlowDirection direction in new[] { FlowDirection.LeftToRight, FlowDirection.RightToLeft })
        {
            var block = new TextBlock { FontSize = 48, FlowDirection = direction, Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
            EmojiText.SetText(block, Rocket); // points to the upper right
            var stage = new Grid { Children = { block } };
            await Settle(stage, new Size(66, 64));
            Color[] pixels = Pixels(stage, new Size(66, 64));
            halves[(int)direction] = [.. Enumerable.Range(0, 2).Select(half => Enumerable.Range(0, 64 * 66).Count(i => i / 66 < 32 && i % 66 / 33 == half && IsColour(pixels[i])))];
        }

        Assert.True(halves[0][1] > halves[0][0] * 1.3, string.Join(' ', halves[0]));
        Assert.True(halves[1][1] > halves[1][0] * 1.3, string.Join(' ', halves[1]));
    });

    /// <summary>Drawn in one colour, in the text's own, as before.</summary>
    [Fact]
    public void WithoutTheFont_TheEmojiLooksAsBefore() => ElementScreen.OnUi(async () =>
    {
        EmojiPictures.Reset(cannotDraw: true);
        try
        {
            var block = new TextBlock { FontSize = 40, Foreground = Brushes.White };
            EmojiText.SetText(block, Face);
            var stage = new Border { Child = block, Background = Brushes.Black };
            await Settle(stage, new Size(80, 60));
            Color[] pixels = Pixels(stage, new Size(80, 60));
            Assert.Equal(0, EmojiPictures.Kept);
            Assert.True(pixels.Count(p => p.R > 200 && p.G > 200 && p.B > 200) > 50);
            Assert.DoesNotContain(pixels, IsColour);
        }
        finally
        {
            EmojiPictures.Reset();
        }
    });

    [Fact]
    public void Pictures_AreKept_ButNotWithoutEnd() => ElementScreen.OnUi(async () =>
    {
        EmojiPictures.Reset();
        var asker = new EmojiPicture(Face);
        Assert.Null(EmojiPictures.Get(Face, 32, asker));
        EmojiPictures.Finish();
        BitmapSource first = Assert.IsAssignableFrom<BitmapSource>(EmojiPictures.Get(Face, 32, asker));
        Assert.True(first.IsFrozen);
        Assert.Same(first, EmojiPictures.Get(Face, 32, asker));

        for (int i = 0; i < 600; i++)
        {
            EmojiPictures.Get(char.ConvertFromUtf32(0x1F300 + i), 32, asker);
        }

        EmojiPictures.Finish();
        Assert.InRange(EmojiPictures.Kept, 500, 512);
        EmojiPictures.Reset();
        await Task.CompletedTask;
    });

    /// <summary>Every kind of card where someone writes, at rest: its text, title and reactions are in colour, and saved as written.</summary>
    [Theory]
    [InlineData("Light", 1)]
    [InlineData("Dark", 1)]
    [InlineData("Light", 2)]
    public void TheCards_ShowEmojiInColour_AndSaveThemAsWritten(string theme, int scale) => ElementScreen.OnUi(async () =>
    {
        EmojiPictures.Reset();
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var pad = new WrapPanel { Resources = resources, Width = 1500, Background = (Brush)resources["WindowBackgroundBrush"] };
        TextElement.SetFontFamily(pad, new FontFamily("Segoe UI"));
        var cards = new List<(CanvasItemViewModel Card, ElementChrome Chrome, int Pictures)>();
        foreach ((CanvasItemType type, string text, int pictures) in Samples())
        {
            CanvasItemViewModel card = await ElementSamples.CreateAsync(ElementRegistry.Default.Get(type), _folder, text: text,
                metadata: new CardMetadata().AddReaction(Thumb).AddReaction(Heart).ToJson());
            card.Title = $"{Rocket} {type}";
            var chrome = new ElementChrome { DataContext = card };
            Border host = ElementScreen.Host(chrome);
            host.Margin = new Thickness(12);
            host.VerticalAlignment = VerticalAlignment.Top;
            pad.Children.Add(host);
            cards.Add((card, chrome, pictures));
        }

        await Settle(pad, new Size(1500, 2200));
        Save(pad, new Size(1500, pad.DesiredSize.Height), $"cards-{theme}-{scale * 100}", scale);
        foreach ((CanvasItemViewModel card, ElementChrome chrome, int pictures) in cards)
        {
            List<EmojiPicture> shown = [.. In<EmojiPicture>(chrome).Where(IsShown)];
            const int extra = 3; // the title and two reactions
            Assert.True(shown.Count >= pictures + extra, $"{card.ItemType}: {string.Join(' ', shown.Select(p => p.Emoji))}");
            Assert.All(shown, p => Assert.True(p.IsInColour, $"{card.ItemType}: {p.Emoji}"));
            Assert.Equal($"{Rocket} {card.ItemType}", card.Title);
            card.Dispose();
        }

        Assert.Equal($"Plan {Face} {Family}\nمرحبا {Heart} بكم\n1\uFE0F\u20E3 first \u2705, \u2713 \u00A9 stay", cards[0].Card.TextContent);
    });

    private static IEnumerable<(CanvasItemType, string, int)> Samples()
    {
        yield return (CanvasItemType.Text, $"Plan {Face} {Family}\nمرحبا {Heart} بكم\n1\uFE0F\u20E3 first \u2705, \u2713 \u00A9 stay", 5);
        yield return (CanvasItemType.BulletList, $"Buy {Face}\n  شاي {Heart} وقهوة\nplain", 2);
        yield return (CanvasItemType.TaskList, $"[x] Done \u2705\n[ ] Launch {Rocket}", 2);
        yield return (CanvasItemType.TreeView, $"src {Face}\n  App {Thumb}", 2);
        yield return (CanvasItemType.Table, new TableElementCore(new TableElementData { Cells = [[$"Item {Face}", "Price"], [$"Tea {Heart}", "12"]] }).Save(), 2);
        yield return (CanvasItemType.Contact, new ContactElementCore(new ContactElementData { Name = $"Sample {Face}", Role = "Engineer", Notes = $"Likes {Heart}" }).Save(), 2);
        yield return (CanvasItemType.Reminder, ReminderElementCore.CreateNew($"Call {Face}", new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero)), TimeZoneInfo.Utc).Save(), 1);
        yield return (CanvasItemType.Agenda, new CalendarElementCore(new CalendarElementData
        {
            Events = [new CalendarEvent { Title = $"Party {Face}", StartUtc = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero), DurationMinutes = 60, Place = $"Home {Heart}" }]
        }, TimeZoneInfo.Utc).Save(), 2);
        yield return (CanvasItemType.Image, $"A caption {Face}", 1);
    }

    /// <summary>With the keyboard a box shows its own text, in one colour; without it the coloured one, and the text never changes.</summary>
    [Fact]
    public void AnEditor_IsInColourAfterItIsLeft_AndTypingStaysAsItWas() => HiddenDesktop.Run(async () =>
    {
        EmojiPictures.Reset();
        using CanvasItemViewModel card = await ElementSamples.CreateAsync(ElementRegistry.Default.Get(CanvasItemType.TaskList), _folder, text: "[ ] one\n[ ] two");
        var other = new TextBox();
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = ElementScreen.LoadResources("Light"), Content = new StackPanel { Children = { ElementScreen.Host(chrome), other } }, Width = 600, Height = 500 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        TextBox box = In<TextBox>(chrome).First(b => b.Text == "one");
        box.Focus();
        box.CaretIndex = 3;
        await HiddenDesktop.TypeAsync(window, $" {Face}!"); // Windows' list types the same two half characters
        Assert.Equal($"one {Face}!", box.Text);
        Assert.Equal(7, box.CaretIndex);
        Assert.Empty(In<EmojiPicture>(box));
        double height = box.ActualHeight;

        other.Focus();
        await HiddenDesktop.SettleAsync();
        await Settle(null, default);
        EmojiPicture picture = Assert.Single(In<EmojiPicture>(box));
        Assert.True(picture.IsVisible && picture.IsInColour);
        Assert.InRange(box.ActualHeight, height - 1, height + 1);
        Assert.Equal($"one {Face}!", box.Text);

        box.Focus();
        await HiddenDesktop.SettleAsync();
        Assert.False(picture.IsVisible);
        await HiddenDesktop.TypeAsync(window, "?");
        Assert.Equal($"one {Face}!?", box.Text);
        other.Focus();
        await Task.Delay(100); // the box that was left is saved
        await HiddenDesktop.SettleAsync();
        Assert.Contains($"[ ] {box.Text}", card.TextContent!, StringComparison.Ordinal);
        window.Close();
    });

    /// <summary>The conversation is in colour, code stays as it is, and a copy of an answer has the emoji, not the pictures.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheChat_ShowsEmojiInColour_AndCopiesThemAsText(string theme) => HiddenDesktop.Run(async () =>
    {
        EmojiPictures.Reset();
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var bus = new SynchronousUiDeliveryBus();
        PadChatTurn[] turns = [.. new[] { $"Ideas for the launch {Rocket}?", $"ما الخطة {Heart}؟" }.Select(q => new PadChatTurn(q, new AnswerPreview(q, bus, _ => { })))];
        turns[0].End($"## Launch {Rocket}\n\n{Face} One **bold {Thumb}** word, \u2713 stays.\n\n- tea {Heart}\n- plain\n\n```\nprint(\"{Face}\")\n```", null);
        turns[1].End($"نبدأ {Rocket} يوم الأحد {Family} مع الفريق.", null);
        var message = new ChatMessageBox(new RelayCommand(() => { }), () => [], _ => false, _ => { });
        var list = new ChatTurnList { ItemsSource = turns, Style = (Style)resources["ChatTurnListStyle"], Height = 420 };
        var composer = new ChatComposer { Message = message, Placeholder = "Ask", Style = (Style)resources["ChatComposerStyle"], Margin = new Thickness(16) };
        var other = new TextBox();
        var stage = new StackPanel { Children = { list, composer, other }, Background = (Brush)resources["SurfaceBrush"] };
        TextElement.SetForeground(stage, (Brush)resources["TextPrimaryBrush"]);
        var window = new Window { Resources = resources, Content = stage, Width = 460, Height = 640 };
        window.Show();
        window.Activate();
        await Settle(null, default);

        List<ChatAnswerText> answers = [.. In<ChatAnswerText>(list)];
        Assert.Equal([Rocket, Face, Thumb, Heart], InDocument(answers[0].Document).Select(p => p.Emoji));
        Assert.Equal([Rocket, Family], InDocument(answers[1].Document).Select(p => p.Emoji));
        Assert.Equal([Rocket, Heart], In<EmojiPicture>(list).Select(p => p.Emoji));
        Assert.All(answers.SelectMany(a => InDocument(a.Document)).Concat(In<EmojiPicture>(list)), p => Assert.True(p.IsInColour, p.Emoji));

        // Nothing goes to the clipboard here: only what a copy would hold is read.
        FlowDocument document = answers[0].Document;
        answers[0].SelectAll();
        int blocks = document.Blocks.Count, symbols = document.ContentStart.GetOffsetToPosition(document.ContentEnd);
        var data = new DataObject();
        data.SetData(DataFormats.Rtf, "old", false);
        data.SetData(DataFormats.Xaml, "old", false);
        data.SetData(DataFormats.XamlPackage, "old", false);
        answers[0].RaiseEvent(new DataObjectCopyingEventArgs(data, isDragDrop: false));
        string copied = (string)data.GetData(DataFormats.UnicodeText)!;
        Assert.Contains($"Launch {Rocket}\r\n{Face} One bold {Thumb} word", copied, StringComparison.Ordinal);
        Assert.Contains($"tea {Heart}", copied, StringComparison.Ordinal);
        Assert.Contains(Rocket, (string)data.GetData(DataFormats.Xaml, false)!, StringComparison.Ordinal);
        Assert.True(((MemoryStream)data.GetData(DataFormats.XamlPackage, false)!).Length > 100);
        Assert.StartsWith("{\\rtf", (string)data.GetData(DataFormats.Rtf, false)!, StringComparison.Ordinal);
        Assert.Equal((blocks, symbols), (document.Blocks.Count, document.ContentStart.GetOffsetToPosition(document.ContentEnd)));

        // One emoji alone.
        EmojiPicture face = InDocument(document).First(p => p.Emoji == Face);
        var place = (InlineUIContainer)LogicalTreeHelper.GetParent(face);
        answers[0].Selection.Select(place.ElementStart, place.ElementEnd);
        data = new DataObject();
        answers[0].RaiseEvent(new DataObjectCopyingEventArgs(data, isDragDrop: false));
        Assert.Equal(Face, data.GetData(DataFormats.UnicodeText));

        // The message box: one colour with the keyboard, coloured without it.
        answers[0].Selection.Select(document.ContentStart, document.ContentStart);
        ChatInputBox box = In<ChatInputBox>(composer).Single();
        box.Focus();
        await HiddenDesktop.TypeAsync(window, $"Hi {Face}");
        Assert.Equal($"Hi {Face}", message.Text);
        Assert.DoesNotContain(In<EmojiPicture>(box), p => p.IsVisible);
        Button button = Assert.Single(Buttons(window));
        Assert.Same(box, EmojiButton.GetOpens(button));
        await Settle(null, default);
        var all = (FrameworkElement)VisualTreeHelper.GetChild(window, 0); // with the button
        Save(all, new Size(all.ActualWidth, all.ActualHeight), $"chat-typing-{theme}");
        double height = box.ActualHeight;
        other.Focus();
        await Settle(null, default);
        EmojiPicture picture = Assert.Single(In<EmojiPicture>(box));
        Assert.True(picture.IsVisible && picture.IsInColour);
        Assert.InRange(box.ActualHeight, height - 1, height + 1);
        Save(stage, new Size(stage.ActualWidth, stage.ActualHeight), $"chat-{theme}");
        window.Close();
    });

    /// <summary>The terminal draws the emoji of two cells in colour, inside those cells; the letters beside them stay as they were.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheTerminal_ShowsEmojiInColour_InsideTheirCells(string theme) => HiddenDesktop.Run(async () =>
    {
        EmojiPictures.Reset();
        using TerminalStage stage = await TerminalStage.OpenAsync(theme: theme, height: 260);
        await stage.FeedAsync($"plain text, \u2713 مرحبا \u6F22\r\nab{Face}cd {Rocket} done \u2705 {Family} {Thumb}|\r\n\u001b[41m {Rocket} \u001b[0m \u001b[8m{Face}\u001b[0m\r\n");
        await Settle(null, default);
        await HiddenDesktop.SettleAsync();
        var size = new Size(stage.View.ActualWidth, stage.View.ActualHeight);
        Save(stage.View, size, $"terminal-{theme}");
        Assert.True(EmojiPictures.Kept >= 5, $"{EmojiPictures.Kept}");

        int width = (int)size.Width;
        Color[] pixels = Pixels(stage.View, size);
        (Point origin, Size cell) = (stage.View.Grid.Origin, stage.View.Grid.Cell);
        Assert.Equal(0, ColouredIn(0, 0, 30)); // no emoji, no colour
        Assert.Equal(0, ColouredIn(1, 0, 2));
        Assert.True(ColouredIn(1, 2, 2) > 40);
        Assert.Equal(0, ColouredIn(1, 4, 3)); // it does not reach the letters after it
        Assert.Equal(0, ColouredIn(2, 5, 2)); // hidden stays hidden

        int ColouredIn(int row, int column, int columns) => Enumerable.Range((int)(origin.Y + (row * cell.Height)), (int)cell.Height)
            .Sum(y => Enumerable.Range((int)Math.Ceiling(origin.X + (column * cell.Width)), (int)(columns * cell.Width)).Count(x => IsColour(pixels[(y * width) + x])));
    });

    /// <summary>The list of quick words opens and closes while someone types; its values are in colour each time.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheOfferedQuickWords_ShowEmojiInColour(string theme) => HiddenDesktop.Run(async () =>
    {
        EmojiPictures.Reset();
        ResourceDictionary resources = ElementScreen.LoadResources(theme);
        var list = new VariableOfferList { Resources = resources };
        var popup = new System.Windows.Controls.Primitives.Popup { Child = list, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };
        var window = new Window { Resources = resources, Content = new Grid { Children = { popup } }, Width = 400, Height = 300 };
        window.Show();
        foreach (string emoji in new[] { Face, Rocket })
        {
            PadVariable Word(string name, string value) => new() { Name = name, Stored = value, IsQuickWord = true };
            list.Show([new QuickWordRow(Word("greet", $"Hello from me {emoji} and welcome"), true), new QuickWordRow(Word("شكر", $"شكرا لك {emoji} جزيلا"), false)], hasNoVariables: false, chooses: false);
            popup.IsOpen = true;
            await Settle(null, default);
            Assert.Equal([emoji, emoji], In<EmojiPicture>(list).Select(p => p.Emoji));
            Assert.All(In<EmojiPicture>(list), p => Assert.True(p.IsVisible && p.IsInColour));
            Save(list, new Size(list.ActualWidth, list.ActualHeight), $"quick-words-{theme}", 2);
            popup.IsOpen = false;
            await HiddenDesktop.SettleAsync();
        }

        window.Close();
    });

    [Fact]
    public void TheButton_OpensTheWindowsList_AtTheBoxInUse_AndFailsQuietly() => HiddenDesktop.Run(async () =>
    {
        (Func<bool> api, Action<TextBox> keys) = (EmojiPanel.ByApi, EmojiPanel.ByKeys);
        try
        {
            var done = new List<string>();
            bool works = true;
            EmojiPanel.ByApi = () => Note("api") && works; // never the real one
            EmojiPanel.ByKeys = b => Note("keys " + b.Name);

            using CanvasItemViewModel card = await ElementSamples.CreateAsync(ElementRegistry.Default.Get(CanvasItemType.TaskList), _folder, text: "[ ] one\n[ ] two");
            var chrome = new ElementChrome { DataContext = card };
            var window = new Window { Resources = ElementScreen.LoadResources("Light"), Content = ElementScreen.Host(chrome), Width = 600, Height = 500 };
            window.Show();
            window.Activate();
            await HiddenDesktop.SettleAsync();
            Assert.Empty(Buttons(window));
            foreach (TextBox box in In<TextBox>(chrome).Where(b => b.IsVisible).ToList())
            {
                box.Name = "Box";
                box.Focus();
                await HiddenDesktop.SettleAsync();
                Button button = Assert.Single(Buttons(window));
                Assert.Equal("Emoji (Win + ;)", button.ToolTip);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(box.IsKeyboardFocused);
                works = !works;
            }

            Assert.Equal(["api", "api", "keys Box"], done);
            EmojiPanel.ByApi = () => throw new InvalidOperationException("no list");
            EmojiPanel.OpenFor(In<TextBox>(chrome).First(b => b.IsVisible));
            window.Close();

            bool Note(string what)
            {
                done.Add(what);
                return true;
            }
        }
        finally
        {
            (EmojiPanel.ByApi, EmojiPanel.ByKeys) = (api, keys);
        }
    });

    [Fact]
    public async Task Variables_AndEmojiStandTogether()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(withAppServices: true);
        PadVariables variables = h.Services.GetRequiredService<PadVariables>();
        await variables.SaveAsync(new PadVariable { Name = "mood" }, $"good {Heart}");
        ElementScreen.OnUi(async () =>
        {
            EmojiPictures.Reset();
            using CanvasItemViewModel card = await ElementSamples.CreateAsync(ElementRegistry.Default.Get(CanvasItemType.Text), _folder, variables: variables,
                text: $"{Face} is {{{{mood}}}} {Rocket}");
            var chrome = new ElementChrome { DataContext = card };
            Border host = ElementScreen.Host(chrome);
            host.Resources = ElementScreen.LoadResources("Light");
            await Settle(host, new Size(400, 300));
            TextBlock block = In<TextBlock>(chrome).Single(b => VariableView.GetText(b) == card.TextContent);
            Assert.Equal([Face, Heart, Rocket], In<EmojiPicture>(block).Select(p => p.Emoji));
            Inline value = block.Inlines.Single(i => i.ToolTip is "{{mood}}");
            Assert.NotNull(value.TextDecorations);
            Assert.Equal($"{Face} is {{{{mood}}}} {Rocket}", card.TextContent);
        });
    }

    [Fact]
    public void TheReactionMenu_IsInColour_AndReadAloud() => ElementScreen.OnUi(() =>
    {
        MenuItem item = ActionMenuBuilder.BuildMenuItem(new ActionDescriptor("card.react.x", Thumb));
        Assert.Single(In<EmojiPicture>(Assert.IsType<TextBlock>(item.Header)));
        Assert.Equal(Thumb, AutomationProperties.GetName(item));
        Assert.Equal("a__b", ActionMenuBuilder.BuildMenuItem(new ActionDescriptor("x", "a_b")).Header);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task APadsShortBadge_IsItsFirstEmoji()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        var pad = await h.CreatePadAsync($"{Family} Home plans");
        await h.Main.InitializeAsync();
        Assert.Equal(Family, h.Main.Boards.Single(b => b.Id == pad.Id).ShortBadge);
    }

    private static IEnumerable<Button> Buttons(Window window) => In<Button>(window).Where(b => AutomationProperties.GetName(b) == "Emoji");

    /// <summary>Lays out until every emoji is drawn and shown.</summary>
    private static async Task Settle(FrameworkElement? content, Size size)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            if (content is not null)
            {
                await ElementScreen.ShowAsync(content, size);
            }

            EmojiPictures.Finish();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            content?.UpdateLayout();
        }
    }

    /// <summary>IsVisible needs a window; this does not.</summary>
    private static bool IsShown(DependencyObject? element)
    {
        for (; element is Visual; element = VisualTreeHelper.GetParent(element))
        {
            if (element is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }
        }

        return true;
    }

    private static Color[] Pixels(FrameworkElement content, Size size)
    {
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        byte[] bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
        return [.. bytes.Chunk(4).Select(b => Color.FromArgb(b[3], b[2], b[1], b[0]))];
    }

    private static bool IsColour(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) > 60;

    private static Rect Coloured(Color[] pixels, int width, double from, double to)
    {
        Rect found = Rect.Empty;
        for (int i = (int)from * width; i < (int)to * width; i++)
        {
            if (IsColour(pixels[i]))
            {
                found.Union(new Rect(i % width, i / width, 1, 1));
            }
        }

        return found;
    }

    private static void Save(FrameworkElement content, Size size, string name, int scale = 1)
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_TEST_PICTURES") is not { Length: > 0 } folder)
        {
            return;
        }

        var bitmap = new RenderTargetBitmap((int)size.Width * scale, (int)size.Height * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using FileStream file = File.Create(Path.Combine(folder, $"{name}.png"));
        png.Save(file);
    }

    /// <summary>In the visual tree, and in a text that is not laid out yet.</summary>
    private static IEnumerable<T> In<T>(DependencyObject parent)
        where T : DependencyObject
    {
        if (parent is TextBlock text)
        {
            foreach (T inline in InInlines<T>(text.Inlines))
            {
                yield return inline;
            }
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && child is not EmojiPicture)
            {
                yield return match;
            }

            foreach (T inner in In<T>(child))
            {
                yield return inner;
            }
        }
    }

    private static IEnumerable<EmojiPicture> InDocument(DependencyObject parent) => LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
        .SelectMany(child => child is EmojiPicture picture ? [picture] : InDocument(child));

    private static IEnumerable<T> InInlines<T>(InlineCollection inlines) => inlines.SelectMany(i => i switch
    {
        InlineUIContainer { Child: T picture } => [picture],
        Span span => InInlines<T>(span.Inlines),
        _ => []
    });
}
