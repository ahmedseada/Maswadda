using System.Collections.ObjectModel;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>One model in the choice: <see cref="Path"/> null is the model from Settings.</summary>
public sealed record ChatModelOption(string? Path, string Label, string Detail, long? Parameters)
{
    // The app's ComboBox shows the closed selection with ToString.
    public override string ToString() => Label;
}

/// <summary>
/// Which installed chat model one feature uses for this one use, without changing Settings. Reusable by any feature that
/// writes with a chat model: show it with <c>ChatModelChoice</c> and pass <see cref="SelectedPath"/> as
/// <see cref="AiTextRequest.ModelPath"/>. Every installed model is offered, whatever its size, with Idrak's own words on how
/// it fits this machine; nothing is downloaded.
/// </summary>
public sealed class ChatModelChoiceViewModel : ObservableObject
{
    private readonly IModelRunner? _models;
    private ChatModelOption _selected;
    private bool _isLoaded;
    private bool _settingsCanRun = true;
    private string? _kept;

    public ChatModelChoiceViewModel(IModelRunner? models)
    {
        _models = models;
        _selected = FromSettings(null);
        Options.Add(_selected);
    }

    public ObservableCollection<ChatModelOption> Options { get; } = [];

    /// <summary>The choice; a null from the list while it reloads is ignored.</summary>
    public ChatModelOption Selected
    {
        get => _selected;
        set
        {
            if (value is not null && SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedPath));
            }
        }
    }

    public string? SelectedPath => _selected.Path;

    /// <summary>Shown only when there is something to choose: a second model, any model while Settings has none that can run, or a kept one.</summary>
    public bool HasChoice => _kept is not null || Options.Count > (_settingsCanRun ? 2 : 1);

    /// <summary>Selects a choice that was saved before. It stays when the model is gone, and says so: Settings' model never takes its place unasked.</summary>
    public void Keep(string? path)
    {
        _kept = path;
        if (path is not null)
        {
            Options.Add(new ChatModelOption(path, NameOf(path), path, null));
            Selected = Options[^1];
            OnPropertyChanged(nameof(HasChoice));
        }
    }

    /// <summary>
    /// Lists the installed chat models, smallest first, in the background, and keeps the choice made before.
    /// <paramref name="settingsModel"/> is the name of the model Settings uses now, or null when none can run.
    /// </summary>
    public async Task RefreshAsync(string? settingsModel, CancellationToken ct = default)
    {
        if (_models is null || (_isLoaded && Options[0].Label == FromSettings(settingsModel).Label))
        {
            return;
        }

        AiResult<IReadOnlyList<ArenaModelInfo>> result = await Task.Run(() => _models.ListModelsAsync(ArenaTaskKind.Chat, ct), ct);
        if (!result.IsSuccess || ct.IsCancellationRequested)
        {
            return;
        }

        string? keep = SelectedPath;
        List<ChatModelOption> installed =
        [
            .. result.Value!
                .OrderBy(m => m.ParameterCount ?? long.MaxValue)
                .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new ChatModelOption(m.Id, Label(m), m.FitReason, m.ParameterCount))
        ];
        if (_kept is { } kept && installed.All(o => o.Path != kept))
        {
            installed.Add(new ChatModelOption(kept, $"{NameOf(kept)} · not installed", kept, null));
        }

        ChatModelOption settings = FromSettings(settingsModel) with { Parameters = result.Value!.FirstOrDefault(m => m.Name == settingsModel)?.ParameterCount };
        Options.Clear();
        Options.Add(settings);
        foreach (ChatModelOption option in installed)
        {
            Options.Add(option);
        }

        _isLoaded = true;
        _settingsCanRun = settingsModel is not null;
        _selected = installed.FirstOrDefault(o => o.Path == keep) ?? settings;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(SelectedPath));
        OnPropertyChanged(nameof(HasChoice));
    }

    private static ChatModelOption FromSettings(string? name) =>
        new(null, name is null ? "Model from Settings (none can run)" : $"From Settings: {name}", "The chat model chosen in Settings → AI & Models.", null);

    private static string NameOf(string path) => System.IO.Path.GetFileName(path.TrimEnd('/', '\\'));

    private static string Label(ArenaModelInfo model)
    {
        string size = model.ParameterCount is > 0 and { } p ? $" · {ModelFitRules.FormatCount(p)}" : string.Empty;
        string fit = model.FitVerdict == MachineFitVerdict.DoesNotFit ? " · may not fit this machine now" : string.Empty;
        return $"{model.Name}{size}{fit}";
    }
}
