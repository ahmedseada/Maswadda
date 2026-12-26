using System.Collections.ObjectModel;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>One model in the choice: <see cref="Path"/> null is the model from Settings. Its words change in place, so an open list stays as it is.</summary>
public sealed class ChatModelOption(string? path, string label, string detail) : ObservableObject
{
    private string _label = label;
    private string _detail = detail;
    private string? _short;

    public string? Path { get; } = path;

    /// <summary>The model's name alone.</summary>
    public string? Name { get; internal set; }

    public string Label
    {
        get => _label;
        internal set
        {
            if (SetProperty(ref _label, value))
            {
                OnPropertyChanged(nameof(Short));
            }
        }
    }

    /// <summary>For the closed list: without the remark on a model.</summary>
    public string Short => _short ?? Label;

    internal void Shorten(string text) => SetProperty(ref _short, text, nameof(Short));

    public string Detail
    {
        get => _detail;
        internal set => SetProperty(ref _detail, value);
    }

    /// <summary>Idrak has said how it fits this machine.</summary>
    internal bool HasFit { get; set; }

    // What a screen reader says for the item.
    public override string ToString() => Label;
}

/// <summary>
/// Which installed chat model one feature uses for this one use, without changing Settings. Reusable by any feature that
/// writes with a chat model: show it with <c>ChatModelChoice</c> and pass <see cref="SelectedPath"/> as
/// <see cref="AiTextRequest.ModelPath"/>. Every installed model is offered, whatever its size: first the names, then Idrak's
/// own words on how each fits this machine. Nothing is downloaded, and reading the list never changes the choice.
/// </summary>
public sealed class ChatModelChoiceViewModel : ObservableObject
{
    private const string SettingsDetail = "The chat model chosen in Settings → AI & Models.";

    private readonly ChatModelListing? _models;
    private readonly ChatModelOption? _first;
    private readonly Func<string, string>? _remark;
    private ChatModelOption _selected;

    /// <param name="first">What can be chosen instead of a model; null for the model from Settings.</param>
    /// <param name="remark">A few words about a model by its name, shown beside it.</param>
    public ChatModelChoiceViewModel(ChatModelListing? models, ChatModelOption? first = null, Func<string, string>? remark = null)
    {
        _models = models;
        _first = first;
        _remark = remark;
        _selected = first ?? new ChatModelOption(null, "Model from Settings", SettingsDetail);
        Options.Add(_selected);
    }

    public ObservableCollection<ChatModelOption> Options { get; } = [];

    /// <summary>The choice; a null from the list is ignored.</summary>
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

    /// <summary>Whether an installed model can be chosen instead of the one from Settings.</summary>
    public bool HasChoice => Options.Count > 1;

    /// <summary>Selects a choice that was saved before, <paramref name="name"/> until the models are read. It stays when the model is gone, and says so: Settings' model never takes its place unasked.</summary>
    public void Keep(string? path, string? name = null)
    {
        if (path is not null)
        {
            ChatModelOption? kept = Options.FirstOrDefault(o => o.Path == path);
            if (kept is null)
            {
                Options.Add(kept = new ChatModelOption(path, name ?? NameOf(path), path) { Name = name });
                OnPropertyChanged(nameof(HasChoice));
            }

            Selected = kept;
        }
    }

    /// <summary>
    /// Shows the installed models by name, smallest first, and the model of Settings; <paramref name="withFits"/> then fills in
    /// how each fits this machine. What could not be read is read again the next time.
    /// </summary>
    public Task ListAsync(bool withFits) => _models is null ? Task.CompletedTask : Task.WhenAll(ShowSettingsAsync(), ShowModelsAsync(withFits));

    /// <summary>The same where the caller knows the model of Settings: its name, or null when none can run.</summary>
    public Task RefreshAsync(string? settingsModel)
    {
        NameSettings(settingsModel);
        return ListAsync(withFits: true);
    }

    /// <summary>Frees the models used before, so the chosen one gets the device's memory. Only for a choice of the user.</summary>
    public async Task UnloadOthersAsync(IModelLeaseManagerPort? models, Action<Exception> onError)
    {
        try
        {
            string? chosen = SelectedPath;
            if (models is not null)
            {
                await Task.Run(() => models.UnloadOtherTextModelsAsync(chosen));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            onError(ex);
        }
    }

    private async Task ShowSettingsAsync()
    {
        if (_first is null && _models!.KnowsSettings)
        {
            NameSettings(await _models.SettingsModelAsync());
        }
    }

    private void NameSettings(string? name) => Options[0].Label = name is null ? "Model from Settings (none can run)" : $"From Settings: {name}";

    private async Task ShowModelsAsync(bool withFits)
    {
        Show(await _models!.NamesAsync(), areFits: false);
        if (withFits && Options.Any(o => o is { Path: not null, HasFit: false }))
        {
            Show(await _models.FitsAsync(), areFits: true);
        }
    }

    private void Show(AiResult<IReadOnlyList<ArenaModelInfo>> read, bool areFits)
    {
        if (!read.IsSuccess)
        {
            return;
        }

        List<ArenaModelInfo> installed = [.. read.Value!.OrderBy(m => m.ParameterCount ?? long.MaxValue).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];
        foreach (ChatModelOption gone in Options.Where(o => o.Path is not null && installed.All(m => m.Id != o.Path)).ToList())
        {
            if (gone == _selected)
            {
                gone.Label = $"{gone.Name ?? NameOf(gone.Path!)} · not installed";
            }
            else
            {
                Options.Remove(gone);
            }
        }

        int place = 1;
        foreach (ArenaModelInfo model in installed)
        {
            ChatModelOption? option = Options.FirstOrDefault(o => o.Path == model.Id);
            if (option is null)
            {
                Options.Insert(Math.Min(place, Options.Count), option = new ChatModelOption(model.Id, Label(model), model.Name));
            }

            option.Name = model.Name;
            if (_remark is not null)
            {
                option.Shorten(model.Name);
            }

            if (areFits || !option.HasFit)
            {
                (option.Label, option.Detail, option.HasFit) = (Label(model), areFits ? model.FitReason : model.Name, areFits);
            }

            place = Options.IndexOf(option) + 1;
        }

        OnPropertyChanged(nameof(HasChoice));
    }

    private static string NameOf(string path) => System.IO.Path.GetFileName(path.TrimEnd('/', '\\'));

    private string Label(ArenaModelInfo model)
    {
        string size = model.ParameterCount is > 0 and { } p ? $" · {ModelFitRules.FormatCount(p)}" : string.Empty;
        string fit = model.FitVerdict == MachineFitVerdict.DoesNotFit ? " · may not fit this machine now" : string.Empty;
        return $"{model.Name}{size}{fit}{(_remark is null ? string.Empty : " · " + _remark(model.Name))}";
    }
}
