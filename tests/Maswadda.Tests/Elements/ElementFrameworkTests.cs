using System.Windows;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>Registry, legacy migration, card metadata, base defaults/overrides and formatter defaults.</summary>
public sealed class ElementFrameworkTests : IDisposable
{
    private static readonly CanvasItemType[] KeptTypes =
    [
        CanvasItemType.Text, CanvasItemType.Image, CanvasItemType.Audio, CanvasItemType.Video, CanvasItemType.Pdf,
        CanvasItemType.File, CanvasItemType.Link, CanvasItemType.Code, CanvasItemType.BulletList, CanvasItemType.TreeView,
        CanvasItemType.TaskList, CanvasItemType.FolderShortcut, CanvasItemType.AppShortcut, CanvasItemType.BoardPortal
    ];

    private static readonly CanvasItemType[] LegacyTypes =
    [
        CanvasItemType.Markdown, CanvasItemType.SectionHeader, CanvasItemType.Callout, CanvasItemType.EmbedBrowser,
        CanvasItemType.Frame, CanvasItemType.FlowShape, CanvasItemType.DecisionMatrix
    ];

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaElementTests_{Guid.NewGuid():N}");
    private readonly FakeVaultStorageService _vault;
    private readonly InlineUiDeliveryBus _bus = new();
    private readonly RecordingNotificationCenter _notifications = new();
    private readonly Guid _boardId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public ElementFrameworkTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _vault = new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    // ------------------------------------------------------------------ registry

    [Fact]
    public void Registry_DiscoversOneDefinitionPerKeptType_AndNoLegacyType()
    {
        ElementRegistry registry = ElementRegistry.Default;

        foreach (CanvasItemType type in KeptTypes)
        {
            ElementDefinition? definition = registry.Find(type);
            Assert.NotNull(definition);
            Assert.Equal(type, definition.Type);
            Assert.False(string.IsNullOrWhiteSpace(definition.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(definition.ResourceDictionaryPath));
        }

        Assert.DoesNotContain(registry.All, d => LegacyElementMigration.IsLegacy(d.Type));
        Assert.Equal(registry.All.Count, registry.All.Select(d => d.Type).Distinct().Count());
    }

    [Fact]
    public void Registry_Slider_IsRegistryDriven_WithoutLegacyOrMediaEntries()
    {
        IReadOnlyList<CanvasItemType> slider = ElementRegistry.Default.SliderEntries.Select(d => d.Type).ToList();

        Assert.Equal(CanvasItemType.Text, slider[0]);
        Assert.Contains(CanvasItemType.Code, slider);
        Assert.Contains(CanvasItemType.BulletList, slider);
        Assert.All(ElementRegistry.Default.All.Where(d => d.Modes.Count > 0), d => Assert.Equal(d.Modes[0] == d.Type, slider.Contains(d.Type))); // a mode is on the switch
        Assert.Contains(CanvasItemType.Link, slider);
        Assert.Contains(CanvasItemType.AppShortcut, slider); // the Shortcut element: Folder and Pad Portal are its modes
        Assert.DoesNotContain(CanvasItemType.FolderShortcut, slider);
        Assert.DoesNotContain(CanvasItemType.BoardPortal, slider);
        Assert.DoesNotContain(slider, LegacyElementMigration.IsLegacy);

        // Files arrive by drop/paste/recording (no "Add file" button);
        Assert.DoesNotContain(CanvasItemType.Image, slider);
        Assert.DoesNotContain(CanvasItemType.File, slider);
    }

    [Fact]
    public void Registry_ResolvesLegacyTypes_ToTheirReplacements()
    {
        ElementRegistry registry = ElementRegistry.Default;
        Assert.Equal(CanvasItemType.Code, registry.Get(CanvasItemType.Markdown).Type);
        Assert.Equal(CanvasItemType.Text, registry.Get(CanvasItemType.SectionHeader).Type);
        Assert.Equal(CanvasItemType.Text, registry.Get(CanvasItemType.Frame).Type);
        Assert.Equal(CanvasItemType.Text, registry.Get(CanvasItemType.FlowShape).Type);
        Assert.Equal(CanvasItemType.Table, registry.Get(CanvasItemType.DecisionMatrix).Type);
        Assert.Equal(CanvasItemType.Text, registry.Get(CanvasItemType.Callout).Type);
        Assert.Equal(CanvasItemType.Link, registry.Get(CanvasItemType.EmbedBrowser).Type);
    }

    [Fact]
    public void Registry_TwoDefinitionsOfAType_AndOneOfARetiredType_Throw()
    {
        Assert.Throws<InvalidOperationException>(() => new ElementRegistry([new TextElementDefinition(), new TextElementDefinition()]));
        Assert.Throws<InvalidOperationException>(() => new ElementRegistry([new LegacyMarkdownDefinition()]));
    }

    [Fact]
    public void Registry_UnregisteredType_FallsBackToEditableGenericElement()
    {
        var registry = new ElementRegistry([new TextElementDefinition()]);
        CanvasItem secret = Item(CanvasItemType.Secret, "Vault Key", "hidden");

        using CanvasItemViewModel vm = registry.CreateViewModel(secret, Services());

        GenericElementViewModel generic = Assert.IsType<GenericElementViewModel>(vm);
        Assert.Equal("SECRET", generic.TypeBadge);
        Assert.True(generic.CanEditText);
        Assert.False(registry.IsRegistered(CanvasItemType.Secret));
    }

    [Fact]
    public void Registry_CreatesTheRightViewModelForEveryKeptType()
    {
        var expected = new Dictionary<CanvasItemType, Type>
        {
            [CanvasItemType.Text] = typeof(TextElementViewModel),
            [CanvasItemType.Image] = typeof(ImageElementViewModel),
            [CanvasItemType.Audio] = typeof(AudioElementViewModel),
            [CanvasItemType.Video] = typeof(VideoElementViewModel),
            [CanvasItemType.Pdf] = typeof(PdfElementViewModel),
            [CanvasItemType.File] = typeof(GenericFileElementViewModel),
            [CanvasItemType.Link] = typeof(LinkElementViewModel),
            [CanvasItemType.Code] = typeof(CodeElementViewModel),
            [CanvasItemType.BulletList] = typeof(BulletListElementViewModel),
            [CanvasItemType.TreeView] = typeof(TreeViewElementViewModel),
            [CanvasItemType.TaskList] = typeof(TaskListElementViewModel),
            [CanvasItemType.FolderShortcut] = typeof(FolderShortcutElementViewModel),
            [CanvasItemType.AppShortcut] = typeof(AppShortcutElementViewModel),
            [CanvasItemType.BoardPortal] = typeof(BoardPortalElementViewModel)
        };

        foreach ((CanvasItemType type, Type vmType) in expected)
        {
            using CanvasItemViewModel vm = Create(Item(type, type.ToString(), null));
            Assert.IsType(vmType, vm);
            Assert.Same(ElementRegistry.Default.Get(type), vm.Definition);
        }
    }

    // ------------------------------------------------------------------ legacy migration (one fixture per legacy type)

    [Fact]
    public void Migration_Markdown_BecomesCodeWithMarkdownLanguage_KeepingEverything()
    {
        CanvasItem legacy = Item(CanvasItemType.Markdown, "Spec", "# Heading\nBody", accent: "#123456", isTask: true);

        CanvasItem migrated = LegacyElementMigration.Migrate(legacy);

        Assert.Equal(CanvasItemType.Code, migrated.ItemType);
        Assert.Equal("markdown", migrated.CodeLanguage);
        AssertSameCommonColumns(legacy, migrated);
        using CodeElementViewModel vm = Assert.IsType<CodeElementViewModel>(Create(legacy));
        Assert.True(vm.IsMarkdown);
        Assert.Equal("## Spec\n\n# Heading\nBody", vm.ToMarkdown());
    }

    [Fact]
    public void Migration_SectionHeader_BecomesANote()
    {
        CanvasItem legacy = Item(CanvasItemType.SectionHeader, "Group", "Group related cards", border: "#6366F1");
        CanvasItem migrated = LegacyElementMigration.Migrate(legacy);
        Assert.Equal((CanvasItemType.Text, "Group related cards"), (migrated.ItemType, migrated.TextContent));
        AssertSameCommonColumns(legacy, migrated);
    }

    [Theory]
    [InlineData("""{"description":"أول مرحلة\nمن العمل","fillColor":"#3B82F6","collapsedChildIds":["6f9619ff-8b86-d011-b42d-00c04fc964ff"]}""", "أول مرحلة\nمن العمل")]
    [InlineData("Old banner text", "Old banner text")]
    [InlineData("{\"description\":", "{\"description\":")] // damaged: nothing is thrown away
    [InlineData("""{"description":null}""", null)]
    [InlineData(null, null)]
    public void Migration_Frame_BecomesASmallNote_AboveItsCards(string? stored, string? text)
    {
        CanvasItem frame = CanvasItem.Create(Guid.NewGuid(), CanvasItemType.Frame, "Sprint", CanvasRect.Create(100, 200, 640, 420), StorageMode.Inline, DateTimeOffset.UnixEpoch, textContent: stored);
        frame.SetCollapsed(true, DateTimeOffset.UnixEpoch);
        CanvasItem note = LegacyElementMigration.Migrate(frame);
        Assert.Equal((frame.Id, CanvasItemType.Text, "Sprint", text), (note.Id, note.ItemType, note.Title, note.TextContent));
        Assert.False(note.IsCollapsed);
        Assert.Equal((100, 420, 244), (note.Bounds.X, note.Bounds.Width, note.Bounds.Bottom)); // where its header ended
        Assert.True(note.Bounds.Height < 120);
        Assert.Equal(stored?.Contains("fillColor", StringComparison.Ordinal) == true ? "#3B82F6" : null, note.AccentColor);
    }

    [Theory]
    [InlineData("""{"shape":1,"text":"جاهز؟"}""", "جاهز؟")]
    [InlineData("Start", "Start")]
    public void Migration_FlowShape_BecomesANoteWithItsLabel(string stored, string text)
    {
        CanvasItem shape = Item(CanvasItemType.FlowShape, "Step", stored);
        CanvasItem note = LegacyElementMigration.Migrate(shape);
        Assert.Equal((shape.Id, CanvasItemType.Text, "Step", text, shape.Bounds), (note.Id, note.ItemType, note.Title, note.TextContent, note.Bounds));
    }

    [Fact]
    public void Migration_DecisionMatrix_BecomesATable_WithWeightsScoresAndTotals()
    {
        const string Stored = """
            {"criteria":[{"id":"c","name":"Cost","weight":3},{"id":"q","name":"الجودة","weight":1.5}],
             "options":[{"id":"a","name":"Train","scores":{"c":8,"q":5}},{"id":"b","name":"Bus","scores":{"c":4}}],"maxScore":10}
            """;
        CanvasItem table = LegacyElementMigration.Migrate(Item(CanvasItemType.DecisionMatrix, "Trip", Stored));
        Assert.Equal((CanvasItemType.Table, "Trip"), (table.ItemType, table.Title));
        Assert.Equal("Option\tCost ×3\tالجودة ×1.5\tTotal\nTrain\t8\t5\t31.5\nBus\t4\t0\t12",
            TableElementCore.Load(table.TextContent).ToPlainText().ReplaceLineEndings("\n").TrimEnd('\n'));

        CanvasItem damaged = LegacyElementMigration.Migrate(Item(CanvasItemType.DecisionMatrix, "Trip", "{broken"));
        Assert.Contains("{broken", TableElementCore.Load(damaged.TextContent).ToPlainText(), StringComparison.Ordinal);
        Assert.Null(LegacyElementMigration.Migrate(Item(CanvasItemType.DecisionMatrix, "Trip", null!)).TextContent);
    }

    [Fact]
    public void Migration_Callout_BecomesTextWithCalloutPreset_UnlessColoursWereCustomised()
    {
        CanvasItem plain = Item(CanvasItemType.Callout, "Heads up", "Careful");
        CanvasItem customised = Item(CanvasItemType.Callout, "Custom", "Mine", border: "#000000", background: "#FFFFFF");

        CanvasItem migratedPlain = LegacyElementMigration.Migrate(plain);
        CanvasItem migratedCustom = LegacyElementMigration.Migrate(customised);

        Assert.Equal(CanvasItemType.Text, migratedPlain.ItemType);
        Assert.Equal(ElementStylePresets.Callout.BackgroundColor, migratedPlain.BackgroundColor);
        Assert.Equal(ElementStylePresets.Callout.BorderColor, migratedPlain.BorderColor);
        Assert.Equal(ElementStylePresets.Callout.AccentColor, migratedPlain.AccentColor);
        Assert.Equal("Careful", migratedPlain.TextContent);

        Assert.Equal(CanvasItemType.Text, migratedCustom.ItemType);
        Assert.Equal("#000000", migratedCustom.BorderColor);
        Assert.Equal("#FFFFFF", migratedCustom.BackgroundColor);
    }

    [Fact]
    public void Migration_EmbedBrowser_BecomesLink_KeepingTheUrl()
    {
        CanvasItem legacy = Item(CanvasItemType.EmbedBrowser, "Docs", "https://example.com/docs");

        CanvasItem migrated = LegacyElementMigration.Migrate(legacy);

        Assert.Equal(CanvasItemType.Link, migrated.ItemType);
        Assert.Equal("https://example.com/docs", migrated.TextContent);
        AssertSameCommonColumns(legacy, migrated);
        using LinkElementViewModel vm = Assert.IsType<LinkElementViewModel>(Create(legacy));
        Assert.True(vm.CanOpenLink);
    }

    [Fact]
    public void Migration_LeavesCurrentTypesUntouched()
    {
        foreach (CanvasItemType type in KeptTypes)
        {
            CanvasItem item = Item(type, "x", "y");
            Assert.Same(item, LegacyElementMigration.Migrate(item));
            Assert.Equal(type, LegacyElementMigration.TargetOf(type));
        }

        Assert.All(LegacyTypes, t => Assert.True(LegacyElementMigration.IsLegacy(t)));
    }

    // ------------------------------------------------------------------ card metadata (reactions)

    [Fact]
    public void CardMetadata_AddsCountsRemovesAndToggles()
    {
        CardMetadata meta = CardMetadata.Empty.AddReaction("👍").AddReaction("😂").AddReaction("👍");

        Assert.Equal(2, meta.Reactions.Count);
        Assert.Equal(new CardReaction("👍", 2), meta.Reactions[0]);

        meta = meta.RemoveReaction("👍");
        Assert.Equal(1, meta.Reactions[0].Count);
        meta = meta.RemoveReaction("👍").ToggleReaction("🔥").ToggleReaction("😂");
        Assert.Equal(new[] { new CardReaction("🔥", 1) }, meta.Reactions);
        Assert.Same(meta, meta.AddReaction("   "));
    }

    [Fact]
    public void CardMetadata_RoundTripsJson_IsTolerant_AndKeepsUnknownProperties()
    {
        Assert.Same(CardMetadata.Empty, CardMetadata.Parse(null));
        Assert.Same(CardMetadata.Empty, CardMetadata.Parse("not json"));
        Assert.Same(CardMetadata.Empty, CardMetadata.Parse("{broken"));
        Assert.Null(CardMetadata.Empty.ToJson());

        CardMetadata parsed = CardMetadata.Parse("{\"reactions\":[{\"emoji\":\"🎉\",\"count\":3}],\"reactionsHidden\":true,\"futureFlag\":42}");
        Assert.True(parsed.ReactionsHidden);
        Assert.Equal(3, parsed.Reactions.Single().Count);

        string json = parsed.AddReaction("✅").ToJson()!;
        Assert.Contains("futureFlag", json);
        CardMetadata reparsed = CardMetadata.Parse(json);
        Assert.Equal(2, reparsed.Reactions.Count);
    }

    [Fact]
    public async Task Reactions_AreStoredInTheModelMetadata_AndShowInTheStrip()
    {
        using CanvasItemViewModel vm = Create(Item(CanvasItemType.Text, "Note", "hi"));
        Assert.False(vm.ShowReactionStrip);

        await ((AsyncRelayCommand)vm.AddReactionCommand).ExecuteAsync("😂");
        await ((AsyncRelayCommand)vm.AddReactionCommand).ExecuteAsync("😂");

        Assert.True(vm.ShowReactionStrip);
        Assert.Equal(2, vm.Reactions.Single().Count);
        Assert.Equal(2, CardMetadata.Parse(vm.Model.Metadata).Reactions.Single().Count);

        await ((AsyncRelayCommand)vm.ToggleReactionsHiddenCommand).ExecuteAsync(null);
        Assert.False(vm.ShowReactionStrip);
        Assert.True(vm.HasReactions);

        await ((AsyncRelayCommand)vm.RemoveReactionCommand).ExecuteAsync("😂");
        await ((AsyncRelayCommand)vm.RemoveReactionCommand).ExecuteAsync("😂");
        Assert.False(vm.HasReactions);
    }

    // ------------------------------------------------------------------ base defaults and overrides

    [Fact]
    public void Base_EffectiveHeight_UsesFoldedHeightWhenCollapsed()
    {
        using CanvasItemViewModel vm = Create(Item(CanvasItemType.Text, "Note", "x"));
        Assert.Equal(vm.Height, vm.EffectiveHeight);

        vm.IsCollapsed = true;
        Assert.Equal(vm.FoldedHeight, vm.EffectiveHeight);
        Assert.True(vm.EffectiveHeight < vm.Height);
    }

    [Theory]
    [InlineData("#FEF3C7", "#000000")]
    [InlineData("#1E293B", "#FFFFFF")]
    [InlineData("#282A36", "#FFFFFF")]
    [InlineData("#DBEAFE", "#000000")]
    public void Base_AutomaticForeground_IsReadableOnCustomBackgrounds(string background, string expectedInk)
    {
        using CanvasItemViewModel vm = Create(Item(CanvasItemType.Text, "Note", "x", background: background));
        Assert.Equal(expectedInk, vm.EffectiveTextColor);
        Assert.True(vm.HasEffectiveTextColor);
    }

    [Fact]
    public void Base_CustomTextColourWins_AndThemeColoursApplyWithoutBackground()
    {
        using CanvasItemViewModel themed = Create(Item(CanvasItemType.Text, "Note", "x"));
        Assert.Null(themed.EffectiveTextColor);

        using CanvasItemViewModel custom = Create(Item(CanvasItemType.Text, "Note", "x", background: "#FEF3C7", textColor: "#FF0000"));
        Assert.Equal("#FF0000", custom.EffectiveTextColor);
    }

    [Fact]
    public void Base_Capabilities_ComeFromTheDefinition()
    {
        using CanvasItemViewModel text = Create(Item(CanvasItemType.Text, "Note", "x"));
        using CanvasItemViewModel code = Create(Item(CanvasItemType.Code, "Code", "x"));
        using CanvasItemViewModel image = Create(Item(CanvasItemType.Image, "Img", "caption"));
        using CanvasItemViewModel link = Create(Item(CanvasItemType.Link, "Link", "https://a.b"));

        Assert.True(text.CanEditText && text.SupportsDirection && text.SupportsMinimal && text.SupportsTextFormatting);
        Assert.True(code.CanEditText);
        Assert.False(code.SupportsDirection);
        Assert.Equal(FlowDirection.LeftToRight, code.Direction);
        Assert.True(image.CanEditCaption && image.UsesSpecializedPreview);
        Assert.False(text.UsesSpecializedPreview);
        Assert.True(link.CanOpenLink && link.UsesSpecializedPreview);
        Assert.False(text.IsFrameless);
    }

    [Fact]
    public void Base_DelegatesRenderingsToTheElementCore_AndSavesIt()
    {
        using LatexElementViewModel formula = Assert.IsType<LatexElementViewModel>(Create(Item(CanvasItemType.Latex, "Area", "a^2")));
        Assert.Equal(LatexElementCore.Load("a^2").ToMarkdown("Area"), formula.ToMarkdown());

        formula.Source = "b^2";
        formula.CommitCommand.Execute(null);

        Assert.StartsWith("{", formula.TextContent);
        Assert.Equal("b^2", Assert.IsType<LatexElementCore>(ElementRegistry.Default.Get(CanvasItemType.Latex).LoadCore(formula.TextContent)).Source);
    }

    [Fact]
    public void Base_AiContextAndSearchText_DefaultToTitleAndPlainText()
    {
        using CanvasItemViewModel tasks = Create(Item(CanvasItemType.TaskList, "Sprint", "[x] Ship\n[ ] Test"));

        Assert.Contains("Sprint", tasks.SearchText);
        Assert.Contains("Ship", tasks.SearchText);
        Assert.Equal("Sprint\n[x] Ship\n[ ] Test", tasks.AiContextText);
    }

    // ------------------------------------------------------------------ formatter defaults (Copy plain / Copy with format)

    [Fact]
    public void Formatters_ProduceMarkdownPerElement()
    {
        using CanvasItemViewModel text = Create(Item(CanvasItemType.Text, "Idea", "Plain body"));
        using CanvasItemViewModel code = Create(Item(CanvasItemType.Code, "Add", "return a + b;", codeLanguage: "csharp"));
        using CanvasItemViewModel bullets = Create(Item(CanvasItemType.BulletList, "Points", "One\nTwo"));
        using CanvasItemViewModel numbered = Create(Item(CanvasItemType.BulletList, "Steps", "One\nTwo", bulletMarker: "Numbered"));
        using CanvasItemViewModel tasks = Create(Item(CanvasItemType.TaskList, "Todo", "[x] Done\n[ ] Open"));
        using CanvasItemViewModel tree = Create(Item(CanvasItemType.TreeView, "Tree", "Root\n  Child"));
        using CanvasItemViewModel link = Create(Item(CanvasItemType.Link, "Docs", "https://example.com"));
        using CanvasItemViewModel portal = Create(Item(CanvasItemType.BoardPortal, "Pad: Ideas", Guid.NewGuid().ToString("D")));

        Assert.Equal("## Idea\n\nPlain body", text.ToMarkdown());
        Assert.Equal("## Add\n\n```csharp\nreturn a + b;\n```", code.ToMarkdown());
        Assert.Equal("## Points\n\n- One\n- Two", bullets.ToMarkdown());
        Assert.Equal("## Steps\n\n1. One\n2. Two", numbered.ToMarkdown());
        Assert.Equal("## Todo\n\n- [x] Done\n- [ ] Open", tasks.ToMarkdown());
        Assert.Equal("## Tree\n\n- Root\n  - Child", tree.ToMarkdown());
        Assert.Equal("[Docs](https://example.com)", link.ToMarkdown());
        Assert.Equal("## Pad: Ideas\n\n", portal.ToMarkdown());

        Assert.Equal("Plain body", text.ToPlainText());
        Assert.Equal("• One\n• Two", bullets.ToPlainText());
        Assert.Equal("[x] Done\n[ ] Open", tasks.ToPlainText());
        Assert.Equal("Root\n  Child", tree.ToPlainText());
    }

    [Fact]
    public void Formatters_FileCardsRenderCaptionAndFileName()
    {
        CanvasItem file = CanvasItem.Create(_boardId, CanvasItemType.File, "Report", CanvasRect.Create(0, 0, 200, 120), StorageMode.ExternalLinked, _now,
            textContent: "Q4 numbers", filePath: Path.Combine(_tempRoot, "report.xlsx"), originalFileName: "report.xlsx");
        using CanvasItemViewModel vm = Create(file);

        Assert.Equal("## Report\n\nQ4 numbers\n\nFile: `report.xlsx`", vm.ToMarkdown());
    }

    // ------------------------------------------------------------------ actions

    [Fact]
    public void ActionList_ReplacesById_AndSortsByGroupThenOrder()
    {
        var list = new ActionList();
        list.Add("b", "Delete", null, ActionGroups.Danger, 0);
        list.Add("a", "Fold", null, ActionGroups.Card, 10);
        list.Add("c", "Open", null, ActionGroups.Open, 5);
        list.Add("a", "Fold (replaced)", null, ActionGroups.Card, 0);
        list.Add("p", "Popover only", null, ActionGroups.Card, 20, ActionPlacement.Popover);

        IReadOnlyList<ActionDescriptor> built = list.Build();
        Assert.Equal(new[] { "c", "a", "p", "b" }, built.Select(a => a.Id));
        Assert.Equal("Fold (replaced)", built[1].Label);
        Assert.DoesNotContain(list.Build(ActionPlacement.ContextMenu), a => a.Id == "p");
        Assert.True(list.Remove("p"));
        Assert.False(list.Contains("p"));
    }

    private CanvasItemViewModel Create(CanvasItem item) => ElementRegistry.Default.CreateViewModel(item, Services());

    private ElementServices Services() => new(_vault, _bus, _notifications, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

    private CanvasItem Item(
        CanvasItemType type,
        string title,
        string? text,
        string? accent = null,
        string? border = null,
        string? background = null,
        string? textColor = null,
        string? codeLanguage = null,
        string? bulletMarker = null,
        bool isTask = false) =>
        CanvasItem.Create(
            _boardId,
            type,
            title,
            CanvasRect.Create(10, 20, 300, 200),
            StorageMode.Inline,
            _now,
            textContent: text,
            zIndex: 3,
            accentColor: accent,
            borderColor: border,
            backgroundColor: background,
            textColor: textColor,
            codeLanguage: codeLanguage,
            bulletMarkerStyle: bulletMarker,
            isTask: isTask,
            isCollapsed: false,
            fontSize: 15);

    private static void AssertSameCommonColumns(CanvasItem legacy, CanvasItem migrated)
    {
        Assert.Equal(legacy.Id, migrated.Id);
        Assert.Equal(legacy.BoardId, migrated.BoardId);
        Assert.Equal(legacy.Title, migrated.Title);
        Assert.Equal(legacy.TextContent, migrated.TextContent);
        Assert.Equal(legacy.Bounds, migrated.Bounds);
        Assert.Equal(legacy.ZIndex, migrated.ZIndex);
        Assert.Equal(legacy.IsTask, migrated.IsTask);
        Assert.Equal(legacy.FontSize, migrated.FontSize);
        Assert.Equal(legacy.CreatedAt, migrated.CreatedAt);
        Assert.Equal(legacy.UpdatedAt, migrated.UpdatedAt);
        Assert.Equal(legacy.Metadata, migrated.Metadata);
    }

    private sealed class LegacyMarkdownDefinition : ElementDefinition
    {
        public override CanvasItemType Type => CanvasItemType.Markdown;
        public override string DisplayName => "Markdown";

        protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
            new GenericElementViewModel(this, model, services);
    }
}
