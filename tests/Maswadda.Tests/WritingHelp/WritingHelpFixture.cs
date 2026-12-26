using Maswadda.Ai.Idrak;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Maswadda.Tests.WritingHelp;

/// <summary>Answers every question the same way and records what was asked.</summary>
internal sealed class ScriptedDialogs(bool accept, Action? whileAsking = null) : IDialogService
{
    public bool Accept { get; set; } = accept;

    public List<(string Title, string Message)> Asked { get; } = [];

    public (string Before, string After)? Compared { get; private set; }

    public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning)
    {
        Asked.Add((title, message));
        whileAsking?.Invoke();
        return Task.FromResult(Accept);
    }

    public Task<bool> ConfirmTextChangeAsync(string title, string message, string before, string after, string confirmLabel = "Apply", string cancelLabel = "Discard")
    {
        Compared = (before, after);
        return ConfirmAsync(title, message);
    }

    public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") =>
        Task.FromResult<string?>(null);

    public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

    public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter") =>
        Task.FromResult<DialogChoice?>(null);
}

internal sealed class RecordedMessages : INotificationCenter
{
    public List<string> Texts { get; } = [];

    public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null) =>
        Texts.Add(message);

    public void ReportCrash(string context, Exception exception) => Texts.Add(exception.ToString());
}

/// <summary>Gives one answer, or (null) works until it is cancelled.</summary>
internal sealed class ScriptedWritingModel(AiResult<string>? answer) : IWritingHelpPort
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<AiResult<string>> CorrectAsync(string text, IProgress<string>? preview = null, CancellationToken ct = default) => AnswerAsync(ct);

    public Task<AiResult<string>> ExplainSimplyAsync(string text, IProgress<string>? preview = null, CancellationToken ct = default) => AnswerAsync(ct);

    private async Task<AiResult<string>> AnswerAsync(CancellationToken ct)
    {
        Started.TrySetResult();
        if (answer is null)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        return answer!;
    }
}

internal static class WritingHelpFixture
{
    /// <summary>A workspace with AI on and one empty pad open.</summary>
    public static async Task<PadWorkspaceHarness> PadAsync(IDialogService dialogs)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(dialogs: dialogs);
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = true });
        Board pad = await h.CreatePadAsync("Pad");
        h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync(pad.Id))!);
        return h;
    }

    public static async Task<CanvasItemViewModel> CardAsync(PadWorkspaceHarness h, string text, string title = "Note")
    {
        CanvasItemViewModel card = (await h.Board.CreateTextNoteWithContentAsync(0, 0, title, text))!;
        h.Board.SelectByIds([card.Id]);
        h.History.ForgetPad(card.BoardId);
        return card;
    }
}

/// <summary>Maswadda's Idrak services over a folder of real models, or over none.</summary>
internal sealed class IdrakServices : IAsyncDisposable
{
    private readonly string _root;
    private readonly ServiceProvider _services;

    private IdrakServices(string root, ServiceProvider services)
    {
        _root = root;
        _services = services;
    }

    public static string? RealModels => Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is { Length: > 0 } models ? models : null;

    public static async Task<IdrakServices> CreateAsync(string? models)
    {
        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaWriting_{Guid.NewGuid():N}");
        string folder = models ?? Directory.CreateDirectory(Path.Combine(root, "Models")).FullName;
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(root, "Data") });
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = folder });
        return new IdrakServices(root, sp);
    }

    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    /// <summary>Links the installed chat model named <paramref name="name"/>; false (and a line of output) when it is not there.</summary>
    public async Task<bool> UseChatModelAsync(string name, ITestOutputHelper output)
    {
        DiscoveredIdrakModel? model = Get<IdrakModelLocator>().Resolve(AiModelSlot.Chat).Candidates
            .FirstOrDefault(m => m.Path.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (model is null)
        {
            output.WriteLine($"{name} is not installed.");
            return false;
        }

        ISettingsService settings = Get<ISettingsService>();
        await settings.SaveAsync(ModelSlotBindings.With(settings.Current, nameof(AiModelSlot.Chat), model.Path));
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}
