using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.Databases;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.App.Elements;

/// <summary>
/// "Ask" (C20): the model gets the question and the names of the tables, and its query comes into the query box. It is
/// never run here: Run is the user's, and <see cref="ReadOnlySql"/>, not the model, decides whether it only reads.
/// </summary>
public sealed partial class DatabaseElementViewModel
{
    private readonly IAskDatabasePort? _asking;
    private AnswerPreview? _preview;
    private string? _askNote;
    private string? _askedOver;
    private bool _isRefused;

    public ICommand AskCommand { get; }

    public ChatModelChoiceViewModel ModelChoice { get; }

    public string Question
    {
        get => ElementCore.Data.Question;
        set
        {
            if (value != ElementCore.Data.Question)
            {
                ElementCore.SetQuestion(value);
                NotifyQuestion();
            }
        }
    }

    public bool HasQuestion => Question.Length > 0;

    public FlowDirection QuestionDirection => ScriptDriftGuard.IsPrimarilyArabic(Question) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>A query is being written; the box shows it and can't be changed.</summary>
    public bool IsAsking => _preview is not null;

    /// <summary>The model is being loaded or reads the names.</summary>
    public bool IsAskWaiting => _preview is { HasText: false };

    /// <summary>What to know before Run, until the query is changed.</summary>
    public string? AskNote
    {
        get => _askNote;
        private set => SetProperty(ref _askNote, value);
    }

    /// <summary>For ✦ (W18): the same query as <see cref="AskCommand"/>, handed over instead of written into the box.</summary>
    internal async Task<AiResult<AskDatabaseReply>> WriteQueryForAsync(string question, string? modelPath, IProgress<string> preview, CancellationToken ct)
    {
        DatabaseConnection connection = ElementCore.Data.Connection;
        if (_asking is null || !connection.IsComplete || Job.IsRunning)
        {
            return AiResult<AskDatabaseReply>.Fail(_asking is null ? "The local AI layer (Idrak) is not installed."
                : Job.IsRunning ? "Something is still running on this card. Cancel it first." : "Set up the connection of this card first.");
        }

        if (_tables.Count == 0)
        {
            await LoadTablesAsync();
            if (_tables.Count == 0 || IsDisposed || connection != ElementCore.Data.Connection)
            {
                return AiResult<AskDatabaseReply>.Fail(HasNotice ? Notice : "No tables were found that this login may see.");
            }
        }

        var request = new AskDatabaseRequest(question, connection.Kind, [.. _tables.Select(t => t.Table)], modelPath);
        return await Task.Run(() => _asking.WriteQueryAsync(request, preview, ct), CancellationToken.None);
    }

    private async Task AskAsync()
    {
        DatabaseConnection connection = ElementCore.Data.Connection;
        if (Question.Trim().Length == 0 || IsHeld)
        {
            return;
        }

        if (!connection.IsComplete)
        {
            await OpenFormAsync();
            return;
        }

        if (Job.IsRunning)
        {
            Notice = "Something is still running. Cancel it first.";
            return;
        }

        await PersistAsync();
        (AskNote, Notice) = (null, string.Empty);
        if (_asking is null)
        {
            Notice = "The local AI layer (Idrak) is not installed.";
            return;
        }

        if (_tables.Count == 0)
        {
            await LoadTablesAsync();
            if (HasNotice || IsDisposed || connection != ElementCore.Data.Connection)
            {
                return;
            }

            if (_tables.Count == 0)
            {
                Notice = "No tables were found that this login may see.";
                return;
            }
        }

        var request = new AskDatabaseRequest(Question, connection.Kind, [.. _tables.Select(t => t.Table)], ModelChoice.SelectedPath);
        AiResult<AskDatabaseReply>? reply = null;
        var preview = new AnswerPreview("Ask", DeliveryBus, _ => { });
        preview.PropertyChanged += OnPreviewChanged;
        (_preview, _askedOver) = (preview, ElementCore.Data.Query);
        NotifyAsking();
        bool done;
        try
        {
            done = await Job.RunAsync("Writing the query…", async ct => reply = await Task.Run(() => _asking.WriteQueryAsync(request, preview, ct), CancellationToken.None));
        }
        finally
        {
            preview.Close();
            preview.PropertyChanged -= OnPreviewChanged;
            _preview = null;
            NotifyAsking();
        }

        if (IsDisposed || connection != ElementCore.Data.Connection || _askedOver != ElementCore.Data.Query)
        {
            return; // an undo or another change came between
        }

        if (!done || reply is not { IsSuccess: true, Value: { } query })
        {
            Notice = done ? reply?.Message ?? "The model wrote no query." : "Cancelled.";
            return;
        }

        Result = null; // rows of the query before would look like the answer
        await WriteQueryAsync(query.Sql);
        string? refusal = ReadOnlySql.Check(query.Sql, connection.Kind).Refusal;
        (_isRefused, Notice) = (refusal is not null, refusal is null ? string.Empty : $"This query can't run as it is. {refusal}");
        AskNote = NoteFor(query.ShownTables, request.Tables.Count, _isRefused, QuestionDirection == FlowDirection.RightToLeft);
    }

    /// <summary>The query was changed, so what was said about the written one no longer holds.</summary>
    private void ForgetAsk()
    {
        AskNote = null;
        if (_isRefused)
        {
            (_isRefused, Notice) = (false, string.Empty);
        }
    }

    private static string? NoteFor(int shown, int all, bool isRefused, bool inArabic)
    {
        string? part = shown == all ? null : inArabic
            ? $"رأى النموذج {shown} من {all} جدولاً. اكتب اسم الجدول في السؤال ليراه."
            : $"The model saw {shown} of {all} tables. Name a table in the question to include it.";
        string? guess = isRefused ? null : inArabic
            ? "اقرأ الاستعلام قبل تشغيله: قد يعمل ومع ذلك يجيب عن سؤال آخر."
            : "Read it before you run it: a query can run and still answer another question.";
        return part is null ? guess : guess is null ? part : $"{guess} {part}";
    }

    private void ReloadAsk()
    {
        if (IsAsking && _askedOver != ElementCore.Data.Query)
        {
            Job.Cancel();
        }

        if (ElementCore.Data.ModelPath is { } path)
        {
            ModelChoice.Keep(path, ElementCore.Data.ModelName);
        }
        else
        {
            ModelChoice.Selected = ModelChoice.Options[0];
        }

        ForgetAsk();
        NotifyQuestion();
    }

    private void NotifyQuestion()
    {
        Notify(nameof(Question), nameof(HasQuestion), nameof(QuestionDirection));
        RaiseCanExecute(AskCommand);
    }

    private void NotifyAsking()
    {
        Notify(nameof(IsAsking), nameof(IsAskWaiting), nameof(Query));
        RaiseCanExecute(AskCommand);
    }

    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AnswerPreview.Text) && sender == _preview)
        {
            Notify(nameof(IsAskWaiting), nameof(Query));
        }
    }

    private void OnSelfChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsSelected) && IsSelected && HasConnection)
        {
            _ = Try(() => ModelChoice.ListAsync(withFits: true));
        }
    }

    private void OnModelChosen(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatModelChoiceViewModel.SelectedPath) && ModelChoice.SelectedPath != ElementCore.Data.ModelPath)
        {
            string? path = ModelChoice.SelectedPath;
            string? name = path is null ? null : ModelChoice.Selected.Name;
            _ = Try(async () =>
            {
                await ApplyAsync(core => core.SetModel(path, name), reload: false);
                await ModelChoice.UnloadOthersAsync(GetAppService<IModelLeaseManagerPort>(), OnError);
            });
        }
    }

    private async Task Try(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnError(ex);
        }
    }
}
