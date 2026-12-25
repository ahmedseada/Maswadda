using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>API Request: a small HTTP client for a developer. It sends only when the user asks.</summary>
public sealed class ApiRequestElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.ApiRequest;
    public override string DisplayName => "API Request";
    public override string Description => "Sends an HTTP request and shows the answer";
    public override string BadgeText => "API";
    public override string BadgeColor => "#0F766E";
    public override string IconKey => "IconElementApiRequest";
    public override ElementCategory Category => ElementCategory.Tools;
    public override int SliderOrder => 28;
    public override Size DefaultSize => new(480, 540);
    public override ElementCapabilities Capabilities => ElementCapabilities.Direction;
    public override string? ResourceDictionaryPath => "Elements/ApiRequest/ApiRequestElement.xaml";

    public override IPersistedElementCore? LoadCore(string? storedText) => ApiRequestElementCore.Load(storedText);

    protected override string? CreateInitialContent() => new ApiRequestElementCore().Save();

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) => new ApiRequestElementViewModel(this, model, services);
}

/// <summary>
/// The API Request card. The card's text holds the form without its secrets; tokens, passwords, keys and a kept answer go
/// to <see cref="IApiSecretStore"/>. Edits stay in this object until a field loses the focus or the request is sent.
/// </summary>
public sealed class ApiRequestElementViewModel : CoreElementViewModel<ApiRequestElementCore>
{
    private readonly ApiSecretViewModel _token = new(ApiRequestRules.TokenKey, false);
    private readonly ApiSecretViewModel _password = new(ApiRequestRules.PasswordKey, false);
    private readonly ApiSecretViewModel _apiKey = new(ApiRequestRules.ApiKeyKey, false);
    private readonly IApiRequestPort? _http;
    private readonly IApiSecretStore? _secrets;
    private readonly IVariableResolver? _variables;
    private CancellationTokenSource? _sending;
    private ApiAnswerViewModel? _answer;
    private string _method = "GET";
    private string _address = string.Empty;
    private ApiBodyKind _bodyKind;
    private string _body = string.Empty;
    private ApiSignIn _signIn;
    private string _user = string.Empty;
    private string _keyHeader = ApiRequestRules.DefaultKeyHeader;
    private int _timeoutSeconds = ApiRequestData.DefaultTimeout;
    private bool _acceptLocalCertificate;
    private bool _keepAnswer;
    private bool _isConfirming;
    private bool _showsHeaders;
    private string _notice = string.Empty;

    public ApiRequestElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        _http = GetAppService<IApiRequestPort>();
        _secrets = GetAppService<IApiSecretStore>();
        _variables = GetAppService<IVariableResolver>();
        Sections = [.. new[] { "Query", "Headers", "Body", "Sign-in", "Options" }.Select(label => new ApiSectionViewModel(label, SelectSection))];
        Sections[0].IsSelected = true;
        SendCommand = new AsyncRelayCommand(() => SendAsync(confirmed: false), onError: OnError, allowReentrancy: true);
        ConfirmSendCommand = new AsyncRelayCommand(() => SendAsync(confirmed: true), onError: OnError, allowReentrancy: true);
        CancelCommand = new RelayCommand(Cancel, onError: OnError);
        SaveCommand = new AsyncRelayCommand(SaveAsync, onError: OnError, allowReentrancy: true);
        AddRowCommand = new RelayCommand<ApiRowList>(list => list?.Rows.Add(new ApiRowViewModel(new ApiRow(), isSaved: false)), onError: OnError);
        RemoveRowCommand = new AsyncRelayCommand<ApiRowViewModel>(RemoveRowAsync, onError: OnError, allowReentrancy: true);
        ForgetSecretCommand = new RelayCommand<ApiSecretViewModel>(Forget, onError: OnError);
        CopyBodyCommand = new RelayCommand(() => CopyText(Answer?.Answer.Body, "The answer"), onError: OnError);
        MakeCardCommand = new AsyncRelayCommand(MakeCardAsync, onError: OnError);
        CopyCurlCommand = new AsyncRelayCommand(CopyCurlAsync, onError: OnError);
        PasteCurlCommand = new AsyncRelayCommand(PasteCurlAsync, onError: OnError);
    }

    /// <summary>Sends the request; a DELETE asks in the card first.</summary>
    public ICommand SendCommand { get; }

    public ICommand ConfirmSendCommand { get; }

    /// <summary>Stops the running request, or closes the DELETE question.</summary>
    public ICommand CancelCommand { get; }

    /// <summary>Saves what was typed, when a field loses the focus.</summary>
    public ICommand SaveCommand { get; }

    public ICommand AddRowCommand { get; }

    public ICommand RemoveRowCommand { get; }

    public ICommand ForgetSecretCommand { get; }

    public ICommand CopyBodyCommand { get; }

    public ICommand MakeCardCommand { get; }

    public ICommand CopyCurlCommand { get; }

    public ICommand PasteCurlCommand { get; }

    public IReadOnlyList<string> Methods => ApiRequestRules.Methods;

    public IReadOnlyList<ApiSectionViewModel> Sections { get; }

    public ApiRowList QueryList { get; } = new("+ Query value", []);

    public ApiRowList HeaderList { get; } = new("+ Header", []);

    public ApiRowList FormList { get; } = new("+ Field", []);

    /// <summary>The rows of the chosen part; null for the parts that are not rows.</summary>
    public ApiRowList? ShownList => Section switch
    {
        "Query" => QueryList,
        "Headers" => HeaderList,
        "Body" when BodyKind == ApiBodyKind.Form => FormList,
        _ => null
    };

    public bool HasShownList => ShownList is not null;

    public bool IsBodyShown => Section == "Body";

    public bool IsBodyTextShown => IsBodyShown && BodyKind is ApiBodyKind.Json or ApiBodyKind.Text;

    public bool IsSignInShown => Section == "Sign-in";

    public bool AreOptionsShown => Section == "Options";

    public string Method
    {
        get => _method;
        set
        {
            // The box sets null while its list changes.
            if (value is not null && SetProperty(ref _method, value))
            {
                IsConfirming = false;
            }
        }
    }

    public string Address
    {
        get => _address;
        set
        {
            if (SetProperty(ref _address, value ?? string.Empty))
            {
                IsConfirming = false;
            }
        }
    }

    public IReadOnlyList<string> BodyKinds { get; } = ["No body", "JSON", "Text", "Form"];

    public int BodyKindIndex
    {
        get => (int)BodyKind;
        set => BodyKind = (ApiBodyKind)Math.Max(0, value);
    }

    public ApiBodyKind BodyKind
    {
        get => _bodyKind;
        set
        {
            if (SetProperty(ref _bodyKind, value))
            {
                Notify(nameof(BodyKindIndex));
                NotifySection();
            }
        }
    }

    public string Body
    {
        get => _body;
        set => SetProperty(ref _body, value ?? string.Empty);
    }

    public IReadOnlyList<string> SignInKinds { get; } = ["No sign-in", "Bearer token", "User name and password", "API key in a header"];

    public int SignInIndex
    {
        get => (int)SignIn;
        set => SignIn = (ApiSignIn)Math.Max(0, value);
    }

    public ApiSignIn SignIn
    {
        get => _signIn;
        set
        {
            if (SetProperty(ref _signIn, value))
            {
                Notify(nameof(SignInIndex), nameof(IsBasic), nameof(IsApiKey), nameof(SignInSecret), nameof(HasSignIn), nameof(SignInSecretLabel));
            }
        }
    }

    public bool IsBasic => SignIn == ApiSignIn.Basic;

    public bool IsApiKey => SignIn == ApiSignIn.ApiKey;

    public bool HasSignIn => SignIn != ApiSignIn.None;

    public string SignInSecretLabel => SignIn switch { ApiSignIn.Basic => "Password", ApiSignIn.ApiKey => "Key", _ => "Token" };

    public ApiSecretViewModel? SignInSecret => SignIn switch
    {
        ApiSignIn.Bearer => _token,
        ApiSignIn.Basic => _password,
        ApiSignIn.ApiKey => _apiKey,
        _ => null
    };

    public string User
    {
        get => _user;
        set => SetProperty(ref _user, value ?? string.Empty);
    }

    public string KeyHeader
    {
        get => _keyHeader;
        set => SetProperty(ref _keyHeader, value ?? string.Empty);
    }

    public int TimeoutSeconds
    {
        get => _timeoutSeconds;
        set => SetProperty(ref _timeoutSeconds, Math.Clamp(value, 1, ApiRequestRules.MaxTimeout));
    }

    public bool AcceptLocalCertificate
    {
        get => _acceptLocalCertificate;
        set => SetProperty(ref _acceptLocalCertificate, value);
    }

    /// <summary>Keeps the last answer for the next time the pad opens, encrypted and apart from the card's text.</summary>
    public bool KeepAnswer
    {
        get => _keepAnswer;
        set => SetProperty(ref _keepAnswer, value);
    }

    public bool IsConfirming
    {
        get => _isConfirming;
        private set => SetProperty(ref _isConfirming, value);
    }

    public string ConfirmText => $"Send DELETE to {ElementCore.Data.Address}?";

    public bool IsSending => _sending is not null;

    public bool CanSend => !IsSending;

    /// <summary>What went wrong, or what an import left out.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                Notify(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => Notice.Length > 0;

    public ApiAnswerViewModel? Answer
    {
        get => _answer;
        private set
        {
            if (SetProperty(ref _answer, value))
            {
                Notify(nameof(HasAnswer));
            }
        }
    }

    public bool HasAnswer => Answer is not null;

    public bool ShowsHeaders
    {
        get => _showsHeaders;
        set => SetProperty(ref _showsHeaders, value);
    }

    private string Section => Sections?.FirstOrDefault(s => s.IsSelected)?.Label ?? "Query";

    private ApiRowList[] Lists => [QueryList, HeaderList, FormList];

    private IEnumerable<ApiRowViewModel> AllRows => Lists.SelectMany(l => l.Rows);

    private ApiSecretViewModel[] SignInSecrets => [_token, _password, _apiKey];

    public override Task CommitEditsAsync()
    {
        IsEditing = false;
        return SaveAsync();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        actions.Add(new ActionDescriptor("api.send", "Send Request", SendCommand)
        {
            Group = ActionGroups.Element, Order = 0, Placement = ActionPlacement.Popover | ActionPlacement.ContextMenu, IsEnabled = CanSend, ToolTip = "Sends the request once (Ctrl+Enter in the card)"
        });
        actions.Add(new ActionDescriptor("api.pasteCurl", "Paste cURL Command", PasteCurlCommand)
        {
            Group = ActionGroups.Element, Order = 1, Placement = ActionPlacement.ContextMenu, ToolTip = "Fills the card from a cURL command on the clipboard. Nothing is sent or run."
        });
        actions.Add(new ActionDescriptor("api.copyCurl", "Copy as cURL", CopyCurlCommand)
        {
            Group = ActionGroups.Element, Order = 2, Placement = ActionPlacement.ContextMenu, ToolTip = "Copies the request with words like YOUR_TOKEN in place of its secrets"
        });
    }

    protected override void OnCoreReloaded()
    {
        ApiRequestData data = ElementCore.Data;
        IReadOnlyCollection<string> saved = SavedKeys();
        Method = data.Method;
        Address = data.Address;
        BodyKind = data.BodyKind;
        Body = data.Body;
        SignIn = data.SignIn;
        User = data.User;
        KeyHeader = data.KeyHeader;
        TimeoutSeconds = data.TimeoutSeconds;
        AcceptLocalCertificate = data.AcceptLocalCertificate;
        KeepAnswer = data.KeepAnswer;
        foreach ((ApiRowList list, IReadOnlyList<ApiRow> rows) in new[] { (QueryList, data.Query), (HeaderList, data.Headers), (FormList, data.Form) })
        {
            list.Rows.Clear();
            foreach (ApiRow row in rows)
            {
                list.Rows.Add(new ApiRowViewModel(row, saved.Contains(ApiRequestRules.RowKey(row.Id))));
            }
        }

        foreach (ApiSecretViewModel secret in SignInSecrets)
        {
            secret.IsSaved = saved.Contains(secret.Key);
        }

        if (Answer is null && data.KeepAnswer && saved.Contains(ApiRequestRules.AnswerKey))
        {
            Answer = LoadAnswer();
        }
    }

    protected override void OnDisposing()
    {
        _sending?.Cancel();
        base.OnDisposing();
    }

    private Task SaveAsync() => IsDisposed ? Task.CompletedTask : TrySaveAsync();

    /// <summary>Puts typed secrets in the store and the rest in the card. True when all of it was saved.</summary>
    private async Task<bool> TrySaveAsync()
    {
        TakeAddressApart();
        try
        {
            foreach (ApiSecretViewModel secret in AllRows.Where(r => r.IsSecret).Select(r => r.Secret).Concat(SignInSecrets).Where(s => s.Input.Length > 0))
            {
                Keep(secret.Key, secret.Input);
                secret.IsSaved = true;
                secret.Input = string.Empty;
            }

            foreach (ApiRowViewModel renamed in AllRows.Where(r => !r.IsSecret && r.Secret.IsSaved))
            {
                Forget(renamed.Secret);
            }

            if (!KeepAnswer && ElementCore.Data.KeepAnswer)
            {
                _secrets?.Set(Id, ApiRequestRules.AnswerKey, null);
            }
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            Notice = "A secret value could not be encrypted and saved, so the card was not saved.";
            return false;
        }

        var next = new ApiRequestElementCore(new ApiRequestData
        {
            Method = Method,
            Address = Address,
            Query = [.. QueryList.Rows.Select(r => r.ToRow())],
            Headers = [.. HeaderList.Rows.Select(r => r.ToRow())],
            BodyKind = BodyKind,
            Body = Body,
            Form = [.. FormList.Rows.Select(r => r.ToRow())],
            SignIn = SignIn,
            User = User,
            KeyHeader = KeyHeader,
            TimeoutSeconds = TimeoutSeconds,
            AcceptLocalCertificate = AcceptLocalCertificate,
            KeepAnswer = KeepAnswer
        });
        if (next.Save() != TextContent)
        {
            await ApplyAsync(core => core.Set(next.Data), reload: false);
        }

        return true;
    }

    /// <summary>A query or a "user:password@" typed in the address moves to its own place, where secrets are protected.</summary>
    private void TakeAddressApart()
    {
        (string address, IReadOnlyList<ApiRow> query, string? user, string? password) = ApiRequestRules.SplitAddress(Address);
        foreach (ApiRow row in query)
        {
            // The name is set last: that puts the value in the hidden box when the name is secret.
            QueryList.Rows.Add(new ApiRowViewModel(row with { Name = string.Empty }, isSaved: false) { Name = row.Name });
        }

        if (user is not null)
        {
            User = user;
            _password.Input = password ?? string.Empty;
            SignIn = ApiSignIn.Basic;
        }

        if (address != Address)
        {
            Address = address;
        }
    }

    private async Task SendAsync(bool confirmed)
    {
        if (IsSending || IsDisposed || _http is null)
        {
            return;
        }

        // Taken before the first await, so that a second click can't send twice.
        using var sending = new CancellationTokenSource();
        _sending = sending;
        Notify(nameof(IsSending), nameof(CanSend));
        Notice = string.Empty;
        try
        {
            // Saving can change the address, which closes the question: a changed request must be confirmed again.
            if (!await TrySaveAsync())
            {
                return;
            }

            if (Method == "DELETE" && !(confirmed && IsConfirming))
            {
                Notify(nameof(ConfirmText));
                IsConfirming = true;
                return;
            }

            IsConfirming = false;
            ApiCall call = await ApiRequestBuilder.BuildAsync(ElementCore.Data, key => _secrets?.Get(Id, key), text => FillAsync(text, withSecrets: true, sending.Token));

            // Looking for a proxy can take a while before the first await inside.
            ApiAnswer answer = await Task.Run(() => _http.SendAsync(call, sending.Token), sending.Token);
            if (!IsDisposed)
            {
                Answer = new ApiAnswerViewModel(answer);
                if (KeepAnswer)
                {
                    SaveAnswer(answer);
                }
            }
        }
        catch (ApiRequestException ex)
        {
            Answer = null;
            Notice = ex.Message;
        }
        catch (OperationCanceledException)
        {
            Notice = "Cancelled. The server may have received the request already.";
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            Notice = "The saved values of this card could not be read or written.";
        }
        finally
        {
            _sending = null;
            Notify(nameof(IsSending), nameof(CanSend));
        }
    }

    private void Cancel()
    {
        IsConfirming = false;
        _sending?.Cancel();
    }

    /// <summary>Fills in the variables of the pad and the app. Without that service a {{name}} stays as written.</summary>
    private Task<VariableText> FillAsync(string text, bool withSecrets, CancellationToken ct = default) =>
        _variables?.ResolveAsync(text, BoardId, withSecrets, ct) ?? Task.FromResult(new VariableText(text, [], false));

    private void Keep(string key, string value) => (_secrets ?? throw new IOException("No secret store.")).Set(Id, key, value);

    private void Forget(ApiSecretViewModel? secret)
    {
        if (secret is not null)
        {
            _secrets?.Set(Id, secret.Key, null);
            secret.Input = string.Empty;
            secret.IsSaved = false;
        }
    }

    private async Task RemoveRowAsync(ApiRowViewModel? row)
    {
        if (row is not null)
        {
            Forget(row.Secret);
            foreach (ApiRowList list in Lists)
            {
                list.Rows.Remove(row);
            }

            await SaveAsync();
        }
    }

    private void SaveAnswer(ApiAnswer answer)
    {
        ApiAnswer kept = answer with
        {
            Body = answer.Body is { } body ? ApiAnswerViewModel.Shorten(body) : null,
            IsCut = answer.IsCut || answer.Body?.Length > ApiAnswerViewModel.MaxShown,
            Headers = [.. answer.Headers.Where(h => !ApiRequestRules.IsSecretName(h.Name))]
        };
        Keep(ApiRequestRules.AnswerKey, ElementJson.Serialize(kept));
    }

    private ApiAnswerViewModel? LoadAnswer()
    {
        try
        {
            return ElementJson.Deserialize<ApiAnswer>(_secrets?.Get(Id, ApiRequestRules.AnswerKey)) is { } answer ? new ApiAnswerViewModel(answer) : null;
        }
        catch (Exception ex) when (ex is JsonException || IsStoreFailure(ex))
        {
            return null;
        }
    }

    private IReadOnlyCollection<string> SavedKeys()
    {
        try
        {
            return _secrets?.Keys(Id) ?? [];
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            Notice = "The saved values of this card could not be read.";
            return [];
        }
    }

    /// <summary>Puts the body on a normal card beside this one, which is stored and searchable like any other.</summary>
    private async Task MakeCardAsync()
    {
        if (Answer is not { HasBody: true } answer || Host?.CreateActionContext().Board is not { } board)
        {
            return;
        }

        string type = answer.Answer.MediaType;
        string language = answer.Answer.IsJson ? "json"
            : type.EndsWith("html", StringComparison.OrdinalIgnoreCase) ? "html"
            : type.EndsWith("xml", StringComparison.OrdinalIgnoreCase) ? "xml"
            : "text";
        Point at = board.FreeSpotBeside(this, CanvasItemType.Code);
        await board.RunAsOneStepAsync("Card from an answer", () =>
            board.CreateElementAtAsync(CanvasItemType.Code, at.X, at.Y, title: $"{Title}: {answer.Status}", textContent: answer.Body, codeLanguage: language, enterEditMode: false));
        string what = answer.HasBodyNote ? "The start of the answer" : "The answer";
        Notifications.Publish("Card made", $"{what} is on a normal card now, which is stored and searchable.", ToastSeverity.Success, NotificationCategory.Feature);
    }

    private async Task CopyCurlAsync()
    {
        if (await TrySaveAsync())
        {
            try
            {
                CopyText(await CurlCommand.WriteAsync(ElementCore.Data, text => FillAsync(text, withSecrets: false)), "The cURL command, without its secrets,");
                Notice = string.Empty;
            }
            catch (ApiRequestException ex)
            {
                Notice = ex.Message;
            }
        }
    }

    private async Task PasteCurlAsync()
    {
        try
        {
            CurlImport import = CurlCommand.Parse(GetAppService<IClipboardPort>()?.InspectClipboard().Text);
            foreach (ApiSecretViewModel old in AllRows.Select(r => r.Secret).Concat(SignInSecrets).ToList())
            {
                Forget(old);
            }

            foreach ((string key, string value) in import.Secrets)
            {
                Keep(key, value);
            }

            Answer = null;
            await ApplyAsync(core => core.Set(import.Data with { KeepAnswer = core.Data.KeepAnswer }));
            Notice = import.Notes.Count == 0 ? string.Empty : $"Left out: {string.Join(", ", import.Notes.Distinct().Take(8))}.";
        }
        catch (ApiRequestException ex)
        {
            Notice = ex.Message;
        }
        catch (Exception ex) when (IsStoreFailure(ex))
        {
            Notice = "The secret values of this command could not be encrypted and saved.";
        }
    }

    private static bool IsStoreFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException or PlatformNotSupportedException;

    private void SelectSection(ApiSectionViewModel selected)
    {
        foreach (ApiSectionViewModel other in Sections.Where(s => s != selected))
        {
            other.IsSelected = false;
        }

        NotifySection();
    }

    private void NotifySection() =>
        Notify(nameof(ShownList), nameof(HasShownList), nameof(IsBodyShown), nameof(IsBodyTextShown), nameof(IsSignInShown), nameof(AreOptionsShown));

    private void OnError(Exception ex) => Notifications.ReportCrash("API request", ex);
}
