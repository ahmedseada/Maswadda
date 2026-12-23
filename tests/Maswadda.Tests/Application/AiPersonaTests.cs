using Maswadda.Application.Ai.Personas;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class AiPersonaTests
{
    private const string TaskPrompt = "Summarize the notes as bullet points.";

    [Fact]
    public void Compose_WithoutPersona_ReturnsTaskPromptUnchanged()
    {
        AiComposedPrompt composed = AiPromptComposer.WithoutPersona.ComposeSystem(TaskPrompt);

        Assert.Equal(TaskPrompt, composed.SystemPrompt);
        Assert.Null(composed.AppliedPersona);
        Assert.Null(composed.ExpectedScript);
    }

    [Fact]
    public void Compose_ProsePersona_PutsPersonaFirstAndKeepsTaskLast()
    {
        var context = new FakePersonaContext(AiPersonaPresets.Teacher);
        var composer = new AiPromptComposer(context);

        AiComposedPrompt composed = composer.ComposeSystem(TaskPrompt);

        Assert.StartsWith("Persona: Teacher.", composed.SystemPrompt);
        Assert.Contains("patient teacher", composed.SystemPrompt);
        Assert.Contains("Tone: warm and encouraging.", composed.SystemPrompt);
        Assert.Contains("Preferred format: numbered steps", composed.SystemPrompt);
        Assert.EndsWith($"Task:\n{TaskPrompt}", composed.SystemPrompt);
        Assert.Same(AiPersonaPresets.Teacher, composed.AppliedPersona);
    }

    [Fact]
    public void Compose_StructuredTask_DropsFormatHintsAndLetsTaskFormatWin()
    {
        var composer = new AiPromptComposer(new FakePersonaContext(AiPersonaPresets.CodeReviewer));

        string system = composer.ComposeSystem("Return ONLY JSON.", AiPromptKind.Structured).SystemPrompt;

        Assert.DoesNotContain("Preferred format", system);
        Assert.Contains("takes precedence over the persona", system);
        Assert.EndsWith("Return ONLY JSON.", system);
    }

    [Fact]
    public void Compose_ArabicPersona_SetsLanguageRuleAndExpectedScript_ExceptForLanguageFixedTasks()
    {
        var composer = new AiPromptComposer(new FakePersonaContext(AiPersonaPresets.FormalArabic));

        AiComposedPrompt prose = composer.ComposeSystem(TaskPrompt);
        AiComposedPrompt translation = composer.ComposeSystem("Translate into English.", AiPromptKind.LanguageFixed);

        Assert.Contains("always answer in Arabic", prose.SystemPrompt);
        Assert.Equal("Arabic", prose.ExpectedScript);
        Assert.DoesNotContain("always answer in Arabic", translation.SystemPrompt);
        Assert.Null(translation.ExpectedScript);
        Assert.Contains("Keep the output language the task below asks for.", translation.SystemPrompt);
    }

    [Fact]
    public void Compose_Request_ExplicitPersonaWinsAndUsePadPersonaFalseSkipsIt()
    {
        var composer = new AiPromptComposer(new FakePersonaContext(AiPersonaPresets.Teacher));

        AiComposedPrompt explicitPersona = composer.Compose(new AiTextRequest("hi") { SystemPrompt = TaskPrompt, Persona = AiPersonaPresets.Concise });
        AiComposedPrompt noPersona = composer.Compose(new AiTextRequest("hi") { SystemPrompt = TaskPrompt, UsePadPersona = false });

        Assert.StartsWith("Persona: Concise.", explicitPersona.SystemPrompt);
        Assert.Equal(TaskPrompt, noPersona.SystemPrompt);
    }

    [Fact]
    public void Compose_Request_PlacesContextSnippetsBeforeThePrompt()
    {
        AiComposedPrompt composed = AiPromptComposer.WithoutPersona.Compose(
            new AiTextRequest("What next?") { Context = ["first note", " ", "second note"] });

        Assert.Equal("Context:\n---\nfirst note\n---\nsecond note\n---\n\nWhat next?", composed.UserPrompt);
    }

    [Fact]
    public void Persona_Validate_RejectsEmptyAndOverlongPersonas()
    {
        Assert.NotNull(new AiPersona { Id = "x", Name = "" , Instructions = "a" }.Validate());
        Assert.NotNull(new AiPersona { Id = "x", Name = "Empty" }.Validate());
        Assert.NotNull(new AiPersona { Id = "x", Name = new string('n', 61), Instructions = "a" }.Validate());
        Assert.Null(new AiPersona { Id = "x", Name = "Ok", Language = AiPersonaLanguage.English }.Validate());
    }

    [Fact]
    public async Task Service_ActiveBoardPersona_FollowsBoardSwitchesAndChanges()
    {
        var repo = new InMemoryPersonaRepository();
        var service = new BoardAiPersonaService(repo, new FakeDateTimeProvider());
        Guid padA = Guid.NewGuid();
        Guid padB = Guid.NewGuid();
        await repo.SetBoardPersonaIdAsync(padA, AiPersonaPresets.Teacher.Id, DateTimeOffset.UtcNow);
        int changes = 0;
        service.ActivePersonaChanged += (_, _) => changes++;

        await service.SetActiveBoardAsync(padA);
        Assert.Equal(AiPersonaPresets.Teacher, service.ActivePersona);

        await service.SetActiveBoardAsync(padB);
        Assert.Null(service.ActivePersona);

        await service.SetBoardPersonaAsync(padB, AiPersonaPresets.Brainstormer.Id);
        Assert.Equal(AiPersonaPresets.Brainstormer, service.ActivePersona);
        Assert.Equal(3, changes);

        // Changing another pad's persona leaves the active one alone.
        await service.SetBoardPersonaAsync(padA, null);
        Assert.Equal(AiPersonaPresets.Brainstormer, service.ActivePersona);
    }

    [Fact]
    public async Task Service_SaveCustomPreset_NeverOverwritesBuiltInsAndDeleteClearsActive()
    {
        var repo = new InMemoryPersonaRepository();
        var service = new BoardAiPersonaService(repo, new FakeDateTimeProvider());
        Guid pad = Guid.NewGuid();

        AiPersona custom = await service.SaveCustomPresetAsync(AiPersonaPresets.Teacher with { Name = " My teacher ", Tone = "strict" });
        Assert.False(custom.IsBuiltIn);
        Assert.True(Guid.TryParse(custom.Id, out _));
        Assert.Equal("My teacher", custom.Name);
        Assert.Equal(AiPersonaPresets.All.Count + 1, (await service.GetAllPresetsAsync()).Count);

        await service.SetActiveBoardAsync(pad);
        await service.SetBoardPersonaAsync(pad, custom.Id);
        Assert.Equal(custom.Id, service.ActivePersona?.Id);

        await service.DeleteCustomPresetAsync(custom.Id);
        Assert.Null(service.ActivePersona);
        Assert.Null(await service.GetBoardPersonaAsync(pad));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteCustomPresetAsync(AiPersonaPresets.Concise.Id));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveCustomPresetAsync(new AiPersona { Id = "", Name = "Blank" }));
    }

    private sealed class FakePersonaContext(AiPersona? persona) : IAiPersonaContext
    {
        public Guid? ActiveBoardId => Guid.Empty;

        public AiPersona? ActivePersona { get; } = persona;

        public event EventHandler? ActivePersonaChanged
        {
            add { }
            remove { }
        }
    }

    internal sealed class InMemoryPersonaRepository : IAiPersonaRepository
    {
        private readonly Dictionary<Guid, string?> _boards = [];
        private readonly Dictionary<string, AiPersona> _custom = [];

        public Task<string?> GetBoardPersonaIdAsync(Guid boardId, CancellationToken ct = default) =>
            Task.FromResult(_boards.GetValueOrDefault(boardId));

        public Task SetBoardPersonaIdAsync(Guid boardId, string? personaId, DateTimeOffset now, CancellationToken ct = default)
        {
            _boards[boardId] = personaId;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AiPersona>> GetCustomPersonasAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AiPersona>>(_custom.Values.ToList());

        public Task SaveCustomPersonaAsync(AiPersona persona, DateTimeOffset now, CancellationToken ct = default)
        {
            _custom[persona.Id] = persona;
            return Task.CompletedTask;
        }

        public Task DeleteCustomPersonaAsync(string personaId, CancellationToken ct = default)
        {
            _custom.Remove(personaId);
            foreach (Guid key in _boards.Where(kv => kv.Value == personaId).Select(kv => kv.Key).ToList())
            {
                _boards[key] = null;
            }

            return Task.CompletedTask;
        }
    }
}
