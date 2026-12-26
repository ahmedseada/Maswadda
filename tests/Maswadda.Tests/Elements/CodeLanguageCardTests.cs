using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>The language of a Code card: the list, Auto, the check, and Markdown on the card. Keys go to windows on a desktop that is never shown.</summary>
public sealed class CodeLanguageCardTests : IAsyncLifetime
{
    private const string Python = "import os\nfrom pathlib import Path\n\ndef names():\n    return [Path(n).stem for n in os.listdir('.')]";
    private const string Notes = "# Release\n\nSome **bold** text and a [link](https://example.com).\n\n- [x] build\n- [ ] ship\n\n1. first\n2. second\n\n| Name | Price |\n|---|---|\n| Tea | 5 |\n\n```csharp\nvar x = 1;\n```";
    private const string Arabic = "# خطة الأسبوع\n\nهذا **ملخص** سريع مع [رابط](https://example.com).\n\n- [x] مراجعة العقد\n- [ ] كتابة التقرير\n\n| البند | المبلغ |\n|---|---|\n| شاي | 5 |\n\n```bash\nnpm run build -- --prod\n```";

    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync();
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    // ------------------------------------------------------------------ Auto

    [Fact]
    public async Task ANewCard_IsAuto_FindsTheLanguageOfWhatIsTyped_AndSavesBothAsOneStep()
    {
        CodeElementViewModel card = await NewAsync();
        Assert.True(card.IsAutoLanguage);
        Assert.Equal("Auto", card.LanguageText);
        Assert.False(card.CanCheckSyntax);
        Assert.Equal("plaintext", (await StoredAsync(card)).CodeLanguage);
        Assert.Equal(string.Empty, card.TextContent ?? string.Empty);

        card.TextContent = Python;
        Assert.Equal("Auto", card.LanguageText); // only after a pause
        await card.LanguageSearch;
        Assert.Equal("Auto: Python", card.LanguageText);
        Assert.Equal("python", card.Model.CodeLanguage);
        Assert.Null((await StoredAsync(card)).TextContent is { Length: > 0 } text ? text : null); // not saved while it is typed

        await card.CommitEditsAsync();
        CanvasItem stored = await StoredAsync(card);
        Assert.Equal((Python, "python"), (stored.TextContent, stored.CodeLanguage));
        Assert.True(AutoCodeLanguage.IsOn(stored));

        // One undo takes the text and the language back, the next one the card.
        await UndoAsync();
        Assert.Equal((string.Empty, "Auto"), (card.TextContent ?? string.Empty, card.LanguageText));
        await card.LanguageSearch;
        Assert.Equal("plaintext", (await StoredAsync(card)).CodeLanguage);
        await UndoAsync();
        Assert.Empty(_h.Board.Items);
    }

    [Fact]
    public async Task LeavingTheCardBeforeThePause_StillSavesTheRightLanguage()
    {
        CodeElementViewModel card = await NewAsync();
        card.TextContent = Python;
        await card.CommitEditsAsync();
        Assert.Equal("python", (await StoredAsync(card)).CodeLanguage);

        card.IsEditing = true;
        card.TextContent = "SELECT id FROM users WHERE id = 1";
        await _h.Board.CommitAllEditsAsync();
        Assert.Equal("sql", (await StoredAsync(card)).CodeLanguage);
    }

    [Fact]
    public async Task ManyLettersInARow_AreOneSearch()
    {
        CodeElementViewModel card = await NewAsync();
        var shown = new List<string>();
        card.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(card.LanguageText) && shown.LastOrDefault() != card.LanguageText)
            {
                shown.Add(card.LanguageText);
            }
        };
        for (int length = 1; length <= Python.Length; length++)
        {
            card.TextContent = Python[..length];
        }

        await card.LanguageSearch;
        Assert.Equal(["Auto: Python"], shown);
    }

    [Fact]
    public async Task TextFromElsewhere_GetsItsLanguage_AndTheLanguageIsStored()
    {
        CodeElementViewModel card = await NewAsync();
        CanvasItem changed = await StoredAsync(card);
        changed.UpdateText(Python, _h.Clock.UtcNow);
        await _h.Items.SaveAsync(changed);
        card.IsEditing = false;
        card.RefreshFromModel(changed);
        await card.LanguageSearch;

        Assert.Equal("Auto: Python", card.LanguageText);
        Assert.Equal((Python, "python"), ((await StoredAsync(card)).TextContent, (await StoredAsync(card)).CodeLanguage));
    }

    [Fact]
    public async Task AChoice_EndsAuto_AndAutoCanComeBack()
    {
        CodeElementViewModel card = await NewAsync();
        card.TextContent = Python;
        await card.CommitEditsAsync();

        await card.ChooseLanguageAsync("Python");
        Assert.Equal((false, "Python"), (card.IsAutoLanguage, card.LanguageText));
        Assert.False(AutoCodeLanguage.IsOn(await StoredAsync(card)));
        card.TextContent = "SELECT id FROM users WHERE id = 1";
        await card.CommitEditsAsync();
        Assert.Equal("python", (await StoredAsync(card)).CodeLanguage);

        await card.ChooseLanguageAsync("Kotlin");
        Assert.Equal(("kotlin", "Kotlin"), ((await StoredAsync(card)).CodeLanguage, card.LanguageText));

        await card.ChooseLanguageAsync("Auto");
        Assert.Equal("Auto: SQL", card.LanguageText);
        await card.ChooseLanguageAsync("auto: something");
        Assert.Equal("Auto: SQL", card.LanguageText);

        // Whoever sets a language on another way (an agent, a command) ends Auto too.
        CanvasItem byAgent = await StoredAsync(card);
        byAgent.SetCodeLanguage("go", _h.Clock.UtcNow);
        card.RefreshFromModel(byAgent);
        Assert.Equal((false, "Go"), (card.IsAutoLanguage, card.LanguageText));
    }

    [Theory]
    [InlineData("csharp", "C#")]
    [InlineData("js", "JavaScript")]
    [InlineData("Kotlin", "Kotlin")]
    [InlineData(null, "C#")]
    public async Task AnOldCard_KeepsItsStoredLanguage(string? stored, string shown)
    {
        CodeElementViewModel card = await AddAsync(stored, Python);
        Assert.Equal((false, shown), (card.IsAutoLanguage, card.LanguageText));
        card.TextContent = Python + "\n";
        await card.LanguageSearch;
        await card.CommitEditsAsync();
        await card.ChooseLanguageAsync(card.LanguageText); // the list was opened and left as it was
        Assert.Equal(stored, (await StoredAsync(card)).CodeLanguage);
        Assert.Null((await StoredAsync(card)).Metadata);
    }

    [Fact]
    public async Task ManyCardsOnOnePad_EachKeepItsOwnLanguageOrFileType_AfterReopening()
    {
        (string Typed, string Shown, bool HasCheck)[] all =
        [
            ("C#", "C#", true), ("python", "Python", true), (".kt", "Kotlin", false), ("Terraform", "Terraform", false), ("main.tf", "main.tf", false),
            (".proto", ".proto", false), ("Dockerfile", "Dockerfile", false), (".env", ".env", false), (".csproj", "XML", false), ("nginx.conf", "nginx.conf", false), ("Auto", "Auto: SQL", false)
        ];
        List<Guid> ids = [];
        foreach ((string typed, _, _) in all)
        {
            CodeElementViewModel card = await NewAsync();
            card.TextContent = "SELECT id FROM users WHERE id = 1";
            await card.CommitEditsAsync();
            await card.ChooseLanguageAsync(typed);
            ids.Add(card.Id);
        }

        Board other = await _h.CreatePadAsync("Other");
        await _h.Main.ShowPadAsync(other.Id);
        await _h.Main.ShowPadAsync(_pad.Id);
        for (int i = 0; i < all.Length; i++)
        {
            var card = (CodeElementViewModel)_h.Board.Items.Single(c => c.Id == ids[i]);
            Assert.Equal((all[i].Shown, all[i].HasCheck, all[i].Typed == "Auto"), (card.LanguageText, card.CanCheckSyntax, card.IsAutoLanguage));
            Assert.Equal("SELECT id FROM users WHERE id = 1", card.TextContent);
            Assert.Contains("```" + card.EffectiveCodeLanguage + "\n", card.ToMarkdown().ReplaceLineEndings("\n"), StringComparison.Ordinal);
        }
    }

    // ------------------------------------------------------------------ what leaves the card

    [Fact]
    public async Task WhatLeavesAnAutoCard_NamesTheFoundLanguage_NeverAuto()
    {
        CodeElementViewModel card = await NewAsync();
        card.TextContent = Python;
        await card.CommitEditsAsync();

        Assert.Equal("python", card.EffectiveCodeLanguage);
        Assert.Contains("```python", card.ToMarkdown(), StringComparison.Ordinal);
        Assert.Contains("```python", Maswadda.App.ClaudeCode.CardPrompt.Build([card]).Text, StringComparison.Ordinal);
        Assert.Equal("python", CanvasItemCopy.Clone(card.Model).CodeLanguage);

        CodeElementViewModel empty = await NewAsync();
        empty.TextContent = "hello";
        await empty.CommitEditsAsync();
        Assert.Equal("plaintext", empty.EffectiveCodeLanguage);
        foreach (CanvasItem item in await _h.Items.GetByBoardIdAsync(_pad.Id))
        {
            Assert.DoesNotContain("auto", item.CodeLanguage, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ------------------------------------------------------------------ settings

    [Fact]
    public async Task ADefaultFromSettings_IsUsed_AndAnOldFileWithTheOldDefaultMeansAuto()
    {
        await _h.Settings.SaveAsync(_h.Settings.Current with { DefaultCodeLanguage = "csharp" });
        CodeElementViewModel card = await NewAsync();
        Assert.Equal((false, "C#", string.Empty), (card.IsAutoLanguage, card.LanguageText, card.TextContent ?? string.Empty));
        Assert.Equal("csharp", (await _h.Settings.LoadAsync()).DefaultCodeLanguage); // chosen now, so it stays

        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Equal("auto", JsonSerializer.Deserialize<AppSettings>("{\"defaultCodeLanguage\":\"csharp\"}", web)!.DefaultCodeLanguage);
        Assert.Equal("python", JsonSerializer.Deserialize<AppSettings>("{\"defaultCodeLanguage\":\"python\"}", web)!.DefaultCodeLanguage);
        Assert.Equal("auto", JsonSerializer.Deserialize<AppSettings>("{}", web)!.DefaultCodeLanguage);
        Assert.DoesNotContain("defaultCodeLanguage", JsonSerializer.Serialize(new AppSettings(), web), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the check

    [Theory]
    [InlineData("csharp", true)]
    [InlineData("json", true)]
    [InlineData("yaml", true)]
    [InlineData("python", true)]
    [InlineData("javascript", true)]
    [InlineData("typescript", true)]
    [InlineData("java", false)]
    [InlineData("go", false)]
    [InlineData("rust", false)]
    [InlineData("cpp", false)]
    [InlineData("sql", false)]
    [InlineData("html", false)]
    [InlineData("xml", false)]
    [InlineData("css", false)]
    [InlineData("powershell", false)]
    [InlineData("bash", false)]
    [InlineData("jinja", false)]
    [InlineData("markdown", false)]
    [InlineData("plaintext", false)]
    public async Task TheCheck_IsOffered_OnlyForLanguagesThatHaveOne_AndNeverOnAnEmptyCard(string language, bool hasCheck)
    {
        CodeElementViewModel card = await AddAsync(language, "{}");
        _h.Board.SelectItem(card, additive: false);
        Assert.Equal(hasCheck, card.CanCheckSyntax);
        Assert.Equal(hasCheck, card.GetActions(_h.Board.CreateActionContext()).Any(a => a.Id == "code.verifySyntax"));
        if (hasCheck)
        {
            Assert.Contains(card.LanguageName, card.CheckSyntaxToolTip, StringComparison.Ordinal);
        }

        card.TextContent = "  ";
        Assert.False(card.CanCheckSyntax);
    }

    [Fact]
    public void ALightCheck_SaysWhatItLookedAt()
    {
        Assert.Equal("Nothing wrong with the brackets, strings and comments (TypeScript light check, the rest is not checked).", LightSyntaxChecker.Check("ts", "let a = 1;")!.Summary);
        Assert.Contains("the rest is not checked", LightSyntaxChecker.Check("python", "x = 1")!.Summary, StringComparison.Ordinal);
        Assert.Equal("No syntax errors (JSON parser).", LightSyntaxChecker.Check("json", "{}")!.Summary);
        Assert.Null(LightSyntaxChecker.Check("rust", "fn main() {}"));
    }

    // ------------------------------------------------------------------ on the screen

    [Fact]
    public void TheList_TakesAPick_ATypedName_AndShowsTheFoundLanguage() => HiddenDesktop.Run(async () =>
    {
        CodeElementViewModel card = await AddAsync("plaintext", string.Empty, auto: true);
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        ComboBox list = In<ComboBox>(chrome).Single();
        Assert.Equal("Auto", list.Text);
        Assert.Equal("Auto", list.Items[1]);
        Assert.Equal(("Type any language or file type", false), (((ComboBoxItem)list.Items[0]).Content, ((ComboBoxItem)list.Items[0]).IsEnabled));
        Assert.Contains("Markdown", list.Items.OfType<string>());

        card.TextContent = Python;
        await card.LanguageSearch;
        await HiddenDesktop.SettleAsync();
        Assert.Equal("Auto: Python", list.Text);

        list.IsDropDownOpen = true;
        await HiddenDesktop.SettleAsync();
        list.SelectedItem = "Go";
        list.IsDropDownOpen = false;
        await WaitAsync(() => Task.FromResult(card.CodeLanguage == "go")); // the list fades out first
        Assert.Equal("Go", list.Text);

        TextBox box = In<TextBox>(list).Single();
        box.Focus();
        box.SelectAll();
        await HiddenDesktop.TypeAsync(window, "java");
        Assert.Equal("go", card.CodeLanguage); // not for every letter
        await HiddenDesktop.PressAsync(window, Key.Enter);
        Assert.Equal(("java", "Java"), (card.CodeLanguage, list.Text));

        box.SelectAll();
        await HiddenDesktop.TypeAsync(window, "kotlin");
        Editor(chrome).Focus();
        await HiddenDesktop.SettleAsync();
        Assert.Equal(("kotlin", "Kotlin"), (card.CodeLanguage, list.Text));

        // "C" stays C, and what is not known stays as typed.
        foreach ((string typed, string shown) in new[] { ("c", "C"), ("Dockerfile", "Dockerfile"), (".proto", ".proto") })
        {
            box.Focus();
            box.SelectAll();
            await HiddenDesktop.TypeAsync(window, typed);
            await HiddenDesktop.PressAsync(window, Key.Enter);
            Assert.Equal((typed, shown), (card.CodeLanguage, list.Text));
        }

        // The one that was picked before can be picked again.
        list.IsDropDownOpen = true;
        await HiddenDesktop.SettleAsync();
        Assert.Equal(".proto", list.Text);
        list.SelectedItem = "Go";
        list.IsDropDownOpen = false;
        await WaitAsync(() => Task.FromResult(card.CodeLanguage == "go"));

        // Choosing Auto while it is on, or closing the list without a pick, changes nothing.
        await card.ChooseLanguageAsync("Auto");
        list.IsDropDownOpen = true;
        list.SelectedItem = "Auto";
        list.IsDropDownOpen = false;
        await WaitAsync(() => Task.FromResult(list.Text == "Auto: Python"));
        Assert.True(card.IsAutoLanguage);
        window.Close();
    });

    [Fact]
    public void Markdown_IsFormatted_BecomesSourceToEdit_AndIsFormattedAgainWhenLeft() => HiddenDesktop.Run(async () =>
    {
        CodeElementViewModel card = await AddAsync("markdown", Notes);
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        MarkdownView view = In<MarkdownView>(chrome).Single();
        Assert.True(view.IsVisible);
        Assert.False(Editor(chrome).IsVisible);
        Assert.DoesNotContain(In<TextBlock>(chrome), t => t.IsVisible && t.Name == "Gutter");

        // A link takes the click itself, so the pad does not start a drag.
        var link = In(view.Document).OfType<System.Windows.Documents.Hyperlink>().Single();
        Rect at = link.ContentStart.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward);
        var viewer = In<System.Windows.Controls.Primitives.IScrollInfo>(view).OfType<UIElement>().First();
        DependencyObject? hit = (DependencyObject?)viewer.InputHitTest(new Point(at.X + 6, at.Y + (at.Height / 2)));
        Assert.Same(link, hit is System.Windows.Documents.Run run ? run.Parent : hit);

        // Double-click, as the pad runs it.
        card.ActivatePrimary();
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.SettleAsync();
        Assert.False(view.IsVisible);
        Assert.True(Editor(chrome).IsKeyboardFocused);
        await HiddenDesktop.TypeAsync(window, "!");
        Assert.Equal(Notes + "!", card.TextContent);

        // Another place on the pad.
        In<TextBox>(In<ComboBox>(chrome).Single()).Single().Focus();
        await HiddenDesktop.SettleAsync();
        Assert.True(view.IsVisible);
        await WaitAsync(async () => (await StoredAsync(card)).TextContent == Notes + "!");

        await UndoAsync();
        Assert.Equal(Notes, card.TextContent);
        Assert.Equal(Notes, view.Markdown);

        // The switch.
        Button edit = In<Button>(chrome).Single(b => b.IsVisible && b.Content is "Edit");
        edit.Command.Execute(edit.CommandParameter);
        await HiddenDesktop.SettleAsync();
        Assert.True(Editor(chrome).IsKeyboardFocused);
        Assert.Equal("Preview", edit.Content);
        edit.Command.Execute(edit.CommandParameter);
        await HiddenDesktop.SettleAsync();
        Assert.True(view.IsVisible);
        Assert.Equal("Edit", edit.Content);
        window.Close();
    });

    [Fact]
    public void TypingMarkdownIntoAnAutoCard_NeverTakesTheEditorAway() => HiddenDesktop.Run(async () =>
    {
        CodeElementViewModel card = await AddAsync("plaintext", string.Empty, auto: true);
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        TextBox editor = Editor(chrome);
        editor.Focus();
        await HiddenDesktop.TypeAsync(window, "## Plan");
        await card.LanguageSearch;
        await HiddenDesktop.SettleAsync();
        Assert.Equal("Auto: Markdown", card.LanguageText);
        Assert.True(editor.IsVisible && editor.IsKeyboardFocused);
        await HiddenDesktop.TypeAsync(window, " B");
        Assert.Equal("## Plan B", card.TextContent);

        In<TextBox>(In<ComboBox>(chrome).Single()).Single().Focus();
        await HiddenDesktop.SettleAsync();
        Assert.False(editor.IsVisible);
        window.Close();
    });

    [Fact]
    public void ThePopup_HasTheSameSwitch_ApartFromTheCardBelowIt() => HiddenDesktop.Run(async () =>
    {
        CodeElementViewModel card = await AddAsync("markdown", Notes);
        ResourceDictionary resources = ElementScreen.LoadResources("Light");
        var chrome = new ElementChrome { DataContext = card };
        var popup = new ContentPresenter { Content = card };
        ElementChrome.SetOwner(popup, card);
        ElementChrome.SetIsPreview(popup, true);
        var both = new System.Windows.Controls.Primitives.UniformGrid { Children = { chrome, popup } };
        var window = new Window { Resources = resources, Content = ElementScreen.Host(both), Width = 900, Height = 600, Left = 10, Top = 10 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();

        MarkdownView view = In<MarkdownView>(popup).Single();
        Assert.True(view.IsVisible && view.IsSelectionEnabled);
        view.DoubleClickCommand!.Execute(true);
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.SettleAsync();
        Assert.True(Editor(popup).IsKeyboardFocused);
        Assert.False(card.IsEditing);
        Assert.True(In<MarkdownView>(chrome).Single().IsVisible);
        await HiddenDesktop.TypeAsync(window, "?");
        Assert.True(Editor(popup).IsKeyboardFocused);

        Button preview = In<Button>(popup).Single(b => b.IsVisible && b.Content is "Preview");
        Assert.False(preview.Focusable);
        preview.Command.Execute(preview.CommandParameter);
        await HiddenDesktop.SettleAsync();
        Assert.True(view.IsVisible);
        Assert.Equal(Notes + "?", view.Markdown);
        await WaitAsync(async () => (await StoredAsync(card)).TextContent == Notes + "?");
        window.Close();
    });

    [Theory]
    [InlineData(false, "Type or paste code")]
    [InlineData(true, "Type or paste Markdown")]
    public void ANewCard_HasTheCursorInItsEditor(bool markdown, string hint) => HiddenDesktop.Run(async () =>
    {
        CodeElementViewModel card = await NewAsync(markdown ? CodeElementDefinition.Markdown : null);
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        await HiddenDesktop.SettleAsync();
        Assert.True(Editor(chrome).IsVisible && Editor(chrome).IsKeyboardFocused);
        Assert.Contains(In<TextBlock>(chrome), t => t.IsVisible && t.Text == hint);
        await HiddenDesktop.TypeAsync(window, "ab");
        Assert.Equal("ab", card.TextContent);
        window.Close();
    });

    [Fact]
    public void TheLanguage_IsShownOnce_InTheListOrInTheHeaderOfAFoldedCard() => HiddenDesktop.Run(async () =>
    {
        CodeElementViewModel card = await AddAsync("python", Python, auto: true);
        (Window window, ElementChrome chrome) = await ShowAsync(card);
        Assert.Equal("Auto: Python", In<ComboBox>(chrome).Single(c => c.IsVisible).Text);
        Assert.DoesNotContain(In<TextBlock>(chrome), t => t.IsVisible && t.Text == "Auto: Python");

        card.IsCollapsed = true;
        await HiddenDesktop.SettleAsync();
        Assert.DoesNotContain(In<ComboBox>(chrome), c => c.IsVisible);
        Assert.Single(In<TextBlock>(chrome), t => t.IsVisible && t.Text == "Auto: Python");
        window.Close();
    });

    // ------------------------------------------------------------------ Quick Open

    [Fact]
    public async Task AMarkdownCardFromTheSearch_StartsAsMarkdown_InItsSource()
    {
        ElementDefinition code = ElementRegistry.Default.Get(CanvasItemType.Code);
        Assert.All(new[] { "markdown", "Mark", "md", "ماركداون" }, w => Assert.Same(CodeElementDefinition.Markdown, code.SearchedAs(w)));
        Assert.All(new[] { "", "m", "code", "كود", "mdx" }, w => Assert.Same(code, code.SearchedAs(w)));

        CodeElementViewModel card = await NewAsync(CodeElementDefinition.Markdown);
        Assert.Equal(("Markdown", "markdown", true, true), (card.Title, (await StoredAsync(card)).CodeLanguage, card.IsMarkdown, card.IsEditing));
        Assert.False(card.IsAutoLanguage);
        await UndoAsync();
        Assert.Empty(_h.Board.Items);
    }

    // ------------------------------------------------------------------ pictures (MASWADDA_TEST_PICTURES)

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void EveryStateOfTheCard_IsDrawn(string theme) => HiddenDesktop.Run(async () =>
    {
        await Draw("new", await AddAsync("plaintext", string.Empty, auto: true));
        CodeElementViewModel found = await AddAsync("python", Python, auto: true);
        await Draw("auto-found", found);
        CodeElementViewModel check = await AddAsync("typescript", "const total = (a: number, b: number): number => {\n  return a + b;\n};");
        await check.RunSyntaxCheckAsync(null);
        await Draw("check-ok", check);
        CodeElementViewModel bad = await AddAsync("json", "{\n  \"name\": \"Maswadda\",\n}");
        await bad.RunSyntaxCheckAsync(null);
        await Draw("check-error", bad);
        await Draw("markdown-empty", await AddAsync("markdown", string.Empty));
        await Draw("markdown-view", await AddAsync("markdown", Notes, height: 476));
        CodeElementViewModel source = await AddAsync("markdown", Notes, height: 476);
        source.IsEditing = true;
        await Draw("markdown-source", source);
        await Draw("markdown-arabic", await AddAsync("markdown", Arabic, height: 476));
        CodeElementViewModel coloured = await AddAsync("markdown", Notes, height: 476);
        coloured.Model.SetBackgroundColor("#FEF3C7", _h.Clock.UtcNow);
        coloured.RefreshFromModel();
        await Draw("markdown-coloured", coloured);

        (Window window, ElementChrome chrome) = await ShowAsync(found, theme);
        ComboBox list = In<ComboBox>(chrome).Single();
        list.IsDropDownOpen = true;
        await HiddenDesktop.SettleAsync();
        await Task.Delay(300);
        var popup = (System.Windows.Controls.Primitives.Popup)list.Template.FindName("PART_Popup", list);
        CardPictures.Save((FrameworkElement)popup.Child, $"list-{theme}", 2);
        window.Close();

        async Task Draw(string name, CodeElementViewModel card)
        {
            ResourceDictionary resources = ElementScreen.LoadResources(theme);
            _h.Board.SelectItem(card, additive: false); // Format and Clear show
            Border pad = ElementScreen.Host(new ElementChrome { DataContext = card });
            pad.Resources = resources;
            pad.Background = (Brush)resources["WindowBackgroundBrush"];
            pad.Padding = new Thickness(12);
            TextOptionsOf(pad);
            await ElementScreen.ShowAsync(pad, new Size(444, name.StartsWith("markdown-", StringComparison.Ordinal) && name != "markdown-empty" ? 500 : 270));
            CardPictures.Save(pad, $"{name}-{theme}", 2);
        }
    });

    private static void TextOptionsOf(FrameworkElement pad) =>
        System.Windows.Documents.TextElement.SetForeground(pad, (Brush)pad.Resources["TextPrimaryBrush"]);

    private async Task<CodeElementViewModel> NewAsync(ElementDefinition? definition = null) =>
        Assert.IsType<CodeElementViewModel>(await (definition ?? ElementRegistry.Default.Get(CanvasItemType.Code))
            .CreateNewAsync(new ElementCreationContext(_h.Board, new Point(300, 300), _h.Main)));

    private async Task<CodeElementViewModel> AddAsync(string? language, string text, bool auto = false, double height = 246)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Code, "Card", CanvasRect.Create(0, 0, 420, height), StorageMode.Inline, _h.Clock.UtcNow, textContent: text, codeLanguage: language);
        if (auto)
        {
            AutoCodeLanguage.Set(item, language!, _h.Clock.UtcNow);
        }

        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return (CodeElementViewModel)_h.Board.Items.Single(i => i.Id == item.Id);
    }

    private async Task<CanvasItem> StoredAsync(CanvasItemViewModel card) => (await _h.Items.GetByIdAsync(card.Id))!;

    private Task UndoAsync() => ((AsyncRelayCommand)_h.Board.UndoCommand).ExecuteAsync(null);

    private static async Task WaitAsync(Func<Task<bool>> done)
    {
        for (int i = 0; i < 300; i++)
        {
            if (await done())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.Fail("It did not happen.");
    }

    private static async Task<(Window, ElementChrome)> ShowAsync(CanvasItemViewModel card, string theme = "Light")
    {
        var chrome = new ElementChrome { DataContext = card };
        var window = new Window { Resources = ElementScreen.LoadResources(theme), Content = ElementScreen.Host(chrome), Width = 700, Height = 520, Left = 20, Top = 10 };
        window.Show();
        window.Activate();
        await HiddenDesktop.SettleAsync();
        return (window, chrome);
    }

    private static TextBox Editor(DependencyObject card) => In<TextBox>(card).Single(b => b.AcceptsReturn);

    private static IEnumerable<object> In(DependencyObject document) =>
        LogicalTreeHelper.GetChildren(document).OfType<DependencyObject>().SelectMany(c => In(c).Prepend(c));

    internal static IEnumerable<T> In<T>(DependencyObject parent)
        where T : class
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T inner in In<T>(child))
            {
                yield return inner;
            }
        }
    }
}
