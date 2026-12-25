using System.ComponentModel;
using Maswadda.App.Settings;
using Maswadda.App.ViewModels;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Ports;

namespace Maswadda.App.ClaudeCode;

/// <summary>The open pad's own agent for "Send to Agent", in Pad ▾. An empty box uses the one from Settings.</summary>
public sealed class PadAgentViewModel : ObservableObject, IDisposable
{
    private readonly BoardViewModel _board;
    private readonly ISettingsService _settings;

    public PadAgentViewModel(BoardViewModel board, ISettingsService settings, INotificationCenter? notifications = null)
    {
        _board = board;
        _settings = settings;
        Box = new TextSettingRow(nameof(BoardViewModel.AgentCommand), "Agent command for this pad", string.Empty, () => _board.AgentCommand, SaveAsync)
        {
            Check = v => CliAgent.Parse(v) is null ? CliAgent.NameProblem : null,
            OnError = ex => notifications?.ReportCrash("Agent of this pad", ex)
        };
        _board.PropertyChanged += OnBoardPropertyChanged;
    }

    public TextSettingRow Box { get; }

    /// <summary>What an empty box stands for.</summary>
    public string Hint => CliAgent.Parse(_settings.Current.DefaultAgentCommand) is { } agent ? $"{agent}, from Settings" : $"{CliAgent.Default}, the default";

    /// <summary>Shows what is saved; text that was typed but not saved goes.</summary>
    public void Refresh()
    {
        Box.Revert();
        Box.Refresh();
        OnPropertyChanged(nameof(Hint));
    }

    public void Dispose() => _board.PropertyChanged -= OnBoardPropertyChanged;

    private Task SaveAsync(string? typed) =>
        _board.ActiveBoard is { } pad ? _board.SetAgentCommandAsync(pad.Id, CliAgent.Parse(typed)) : Task.CompletedTask;

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.AgentCommand))
        {
            Refresh();
        }
    }
}
