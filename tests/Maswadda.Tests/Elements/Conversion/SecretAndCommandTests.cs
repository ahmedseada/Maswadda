using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.Elements.Conversion;

[Trait("Category", "Conversion")]
public sealed class SecretAndCommandTests
{
    private const string Plain = "hunter2-top-secret";
    private readonly ConversionTestKit _kit = new();

    private CanvasItem SecretCard() => _kit.Samples().Single(c => c.ItemType == CanvasItemType.Secret);

    [Fact]
    public void Secret_IsNeverOfferedAnyTarget()
    {
        CanvasItem secret = SecretCard();
        Assert.Equal(ConversionMessages.SecretRefused, _kit.Service.WhyNotConvertible(secret));
        IReadOnlyList<ConversionOption> options = _kit.Service.GetConvertOptions([secret]);
        Assert.NotEmpty(options);
        Assert.All(options, o => Assert.False(o.IsAvailable));
        Assert.All(options, o => Assert.DoesNotContain(Plain, o.Preview, StringComparison.Ordinal));
        Assert.False(_kit.Service.PlanConvert([secret], CanvasItemType.Text).Succeeded);
    }

    [Fact]
    public void Secret_CannotBeSplitCombinedOrSelected()
    {
        CanvasItem secret = SecretCard();
        CanvasItem note = _kit.Card(CanvasItemType.Text, "note", y: 400);
        Assert.False(_kit.Service.PreviewSplit(secret, SplitMode.Lines).IsAvailable);
        Assert.False(_kit.Service.PlanSplit(secret, new ConversionBoardContext([], 0), new SplitOptions(SplitMode.Lines)).Succeeded);
        Assert.Contains("Secret", _kit.Service.WhyNotCombinable([secret, note]), StringComparison.Ordinal);
        Assert.All(_kit.Service.GetCombineOptions([secret, note]), o => Assert.False(o.IsAvailable));
        Assert.False(_kit.Service.PlanCombine([secret, note], CanvasItemType.Text, new ConversionBoardContext([], 0)).Succeeded);
        Assert.NotNull(_kit.Service.WhyNotSelectable(secret, "x"));
    }

    [Fact]
    public void EveryAdapter_RefusesSensitiveContent()
    {
        foreach (IElementContentAdapter adapter in _kit.Registry.Adapters)
        {
            ContentImportResult result = adapter.FromContent(ElementContent.Sensitive, _kit.Context);
            Assert.False(result.IsAccepted, $"{adapter.Type} accepted secret content");
        }
    }

    [Fact]
    public void NoPlanEverWritesTheSecretValueIntoAnotherCard()
    {
        CanvasItem secret = SecretCard();
        foreach (IElementContentAdapter adapter in _kit.Registry.Targets)
        {
            ConversionPlan plan = _kit.Service.PlanConvert([secret], adapter.Type);
            IEnumerable<string?> texts = plan.Change.AddedItems.Concat(plan.Change.UpdatedItems.Select(u => u.After)).Select(i => i.TextContent);
            Assert.All(texts, t => Assert.DoesNotContain(Plain, t ?? string.Empty, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void TextCanBecomeASecret_EncryptedImmediately()
    {
        CanvasItem note = _kit.Card(CanvasItemType.Text, "GitHub token: ghp_abc123", "Note");
        ConversionOption option = _kit.Service.EvaluateConvert([note], CanvasItemType.Secret);
        Assert.Equal(ConversionFidelity.Lossy, option.Fidelity);
        Assert.DoesNotContain("ghp_abc123", option.Preview, StringComparison.Ordinal);

        CanvasItem after = _kit.Service.PlanConvert([note], CanvasItemType.Secret).Change.UpdatedItems[0].After;
        Assert.DoesNotContain("ghp_abc123", after.TextContent, StringComparison.Ordinal);
        SecretElementCore core = SecretElementCore.Load(after.TextContent);
        Assert.Equal("GitHub token", core.Label);
        Assert.True(core.TryGetValue(_kit.Protector!, out string value, out _));
        Assert.Equal("ghp_abc123", value);
        Assert.Equal("GitHub token", after.Title);
    }

    [Fact]
    public void OnlyTypedText_BecomesASecret()
    {
        IReadOnlyList<CanvasItem> samples = _kit.Samples();
        foreach (CanvasItemType type in new[] { CanvasItemType.Timer, CanvasItemType.Link, CanvasItemType.QrCode, CanvasItemType.Counter })
        {
            Assert.False(_kit.Service.EvaluateConvert([samples.Single(c => c.ItemType == type)], CanvasItemType.Secret).IsAvailable, type.ToString());
        }

        Assert.True(_kit.Service.EvaluateConvert([_kit.Card(CanvasItemType.Code, "sk-live-123", language: "text")], CanvasItemType.Secret).IsAvailable);
    }

    [Fact]
    public void WithoutAProtector_SecretIsGreyedOut()
    {
        var kit = new ConversionTestKit(withProtector: false);
        ConversionOption option = kit.Service.EvaluateConvert([kit.Card(CanvasItemType.Text, "token")], CanvasItemType.Secret);
        Assert.False(option.IsAvailable);
        Assert.Contains("not available", option.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("convert to task list", ConversionCommandKind.Convert, CanvasItemType.TaskList)]
    [InlineData("Convert this into a table.", ConversionCommandKind.Convert, CanvasItemType.Table)]
    [InlineData("make it a tree", ConversionCommandKind.Convert, CanvasItemType.TreeView)]
    [InlineData("turn into bullets", ConversionCommandKind.Convert, CanvasItemType.BulletList)]
    [InlineData("combine into a table", ConversionCommandKind.Combine, CanvasItemType.Table)]
    [InlineData("merge these into a list", ConversionCommandKind.Combine, CanvasItemType.BulletList)]
    public void VoicePhrases_ParseToCommands(string phrase, ConversionCommandKind kind, CanvasItemType target)
    {
        Assert.True(ConversionCommands.TryParse(phrase, out ConversionCommand? command));
        Assert.Equal(kind, command.Kind);
        Assert.Equal(target, command.Target);
    }

    [Theory]
    [InlineData("split this into cards", SplitMode.Lines)]
    [InlineData("split into paragraphs", SplitMode.Paragraphs)]
    [InlineData("split into items", SplitMode.Items)]
    [InlineData("split", SplitMode.Lines)]
    public void SplitPhrases_ParseWithTheirMode(string phrase, SplitMode mode)
    {
        Assert.True(ConversionCommands.TryParse(phrase, out ConversionCommand? command));
        Assert.Equal(ConversionCommandKind.Split, command.Kind);
        Assert.Equal(mode, command.SplitMode);
    }

    [Fact]
    public void UndoAndUnknownPhrases()
    {
        Assert.True(ConversionCommands.TryParse("undo conversion", out ConversionCommand? undo));
        Assert.Equal(ConversionCommandKind.UndoConversion, undo.Kind);
        Assert.False(ConversionCommands.TryParse("open the settings", out _));
        Assert.False(ConversionCommands.TryParse("convert to banana", out _));
    }

    [Fact]
    public void QuickOpenEntries_CoverConvertSplitCombineAndUndo()
    {
        IReadOnlyList<ConversionCommandEntry> entries = ConversionCommands.Entries(_kit.Registry);
        Assert.Contains(entries, e => e.Label == "Convert card to Task list");
        Assert.Contains(entries, e => e.Command.Kind == ConversionCommandKind.Split && e.Command.SplitMode == SplitMode.Items);
        Assert.Contains(entries, e => e.Label == "Combine selected cards into Table");
        Assert.Contains(entries, e => e.Command.Kind == ConversionCommandKind.UndoConversion);
        Assert.All(entries.Where(e => e.Command.Kind == ConversionCommandKind.Convert), e => Assert.True(ConversionCommands.TryParse(e.Phrase, out _), e.Phrase));
    }
}
