using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>
/// Web link (URL in <c>text_content</c>). The card shows one of three views (<see cref="LinkView"/>), chosen on the card: the
/// page itself (<see cref="CardWebView"/>), its content to read, or its title, description and picture. What the last two
/// show is fetched when the link is created, its URL is edited or the user presses Refresh, or comes from the loaded page,
/// and is cached in the vault. The popup browses the page. Also hosts migrated Browser cards.
/// </summary>
public sealed class LinkElementDefinition : ElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Link;
    public override string DisplayName => "Web Link";
    public override IReadOnlyList<string> OtherNames => ["url", "website", "page", "bookmark", "رابط", "موقع"];
    public override string Description => "A web page on a card: the page itself, its text to read, or its title and picture";
    public override string BadgeText => "LINK";
    public override string BadgeColor => "#0284C7";
    public override string IconKey => "IconGlobe";
    public override ElementCategory Category => ElementCategory.Web;
    public override int SliderOrder => 0;
    public override ElementCapabilities Capabilities => ElementCapabilities.TextFormatting;
    public override MediaFit? DefaultMediaFit => MediaFit.Fit;
    public override string? ResourceDictionaryPath => "Elements/Web/LinkElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new LinkElementViewModel(this, model, services);

    public override async Task<CanvasItemViewModel?> CreateNewAsync(ElementCreationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string? url = await context.Services.PromptAsync(
            "Add Web Link",
            "Enter webpage URL to pin onto the board (its title, description and image are fetched once):",
            initialValue: "https://",
            placeholder: "https://example.com");

        if (string.IsNullOrWhiteSpace(url) || string.Equals(url.Trim(), "https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        System.Windows.Point origin = context.TopLeftFor(DefaultSize);
        return await context.Board.CreateLinkAtAsync(origin.X, origin.Y, url.Trim());
    }
}

public sealed class LinkElementViewModel : CanvasItemViewModel, ICardPage
{
    private const int PictureWidth = 720;

    private LinkPreview? _preview;
    private bool _cacheChecked;
    private bool _isFetching;
    private string? _previewError;
    private ImageSource? _favicon;
    private ImageSource? _previewImage;
    private string _editableUrl = string.Empty;
    private CancellationTokenSource? _fetchCts;
    private string? _pageProblem;
    private string? _readerText;
    private bool _isReaderLooked;
    private int _reload;
    private bool _isSoundOn;
    private bool _isPagePlaying;

    public LinkElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
        RefreshPreviewCommand = new AsyncRelayCommand(RefreshAsync, onError: ex => Notifications.ReportCrash("Refresh Link Preview", ex), allowReentrancy: true);
        CancelFetchCommand = new RelayCommand(CancelFetch, () => IsFetching);
        OpenInBrowserCommand = BoardCommand(b => b.OpenPrimaryExternalCommand);
        SetViewCommand = new AsyncRelayCommand<string>(name => LinkViews.Parse(name) is { } view ? SetViewAsync(view) : Task.CompletedTask,
            onError: ex => Notifications.ReportCrash("Link View", ex), allowReentrancy: true);
        ToggleSoundCommand = new RelayCommand(() => IsSoundOn = !IsSoundOn);
        ReaderPicture = LoadReaderPictureAsync;
        EditUrlCommand = new RelayCommand(BeginEditUrl);
    }

    /// <summary>Fetches the page again (title, description, favicon, image) and replaces the cache.</summary>
    public ICommand RefreshPreviewCommand { get; }

    public ICommand CancelFetchCommand { get; }

    /// <summary>Opens the URL in the default browser (the card title is this link).</summary>
    public ICommand OpenInBrowserCommand { get; }

    /// <summary>Shows the view named by the parameter ("page", "reader" or "summary").</summary>
    public ICommand SetViewCommand { get; }

    public ICommand ToggleSoundCommand { get; }

    public ICommand EditUrlCommand { get; }

    /// <summary>The URL (stored in TextContent).</summary>
    public string Url => TextContent ?? string.Empty;

    /// <summary>Why <see cref="LinkTarget"/> is null.</summary>
    public const string NotAnAddress = "With its variables filled in, this is not a web address that can be opened. A secret variable can't be part of one.";

    /// <summary>The URL's host ("example.com"), or the raw text when it is not a URL.</summary>
    public string LinkHost => HttpUrl.TryParse(LinkTarget, assumeHttps: true, out Uri? uri) ? uri.Host : Url;

    /// <summary>
    /// The address with its variables filled in; it must be a web address, whatever the values are. Null when it is not, or
    /// when a secret is in it: an address is seen by the browser's history and by every server on the way.
    /// </summary>
    public override string? LinkTarget
    {
        get
        {
            if (PiecesOf(Url) is not { } pieces)
            {
                return Url;
            }

            return !pieces.Any(p => p.IsSecret) && HttpUrl.TryParse(Filled(Url), assumeHttps: true, out Uri? uri) ? uri.AbsoluteUri : null;
        }
    }

    public override bool CanOpenLink => !string.IsNullOrWhiteSpace(TextContent);

    /// <summary>The URL is edited in place ("Edit URL").</summary>
    public override bool CanEditText => true;

    /// <summary>The preview is a live WebView2 browser.</summary>
    public override bool UsesSpecializedPreview => true;

    // ---------------------------------------------------------------- page preview

    public LinkPreview? Preview => _preview;

    public bool HasPreview => _preview is not null;

    /// <summary>The page's title, else the card title.</summary>
    public string PageTitle => _preview?.Title is { Length: > 0 } title ? title : Title;

    public string? PageDescription => _preview?.Description;

    public bool HasDescription => !string.IsNullOrWhiteSpace(PageDescription);

    /// <summary>The page's own reading direction: an Arabic title and description read from the right on any card.</summary>
    public FlowDirection PageDirection =>
        TextDirectionRules.DetectRightToLeft(PageTitle, PageDescription) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>"Site name · host", or the host.</summary>
    public string SiteLabel => _preview?.SiteName is { Length: > 0 } site && !string.Equals(site, LinkHost, StringComparison.OrdinalIgnoreCase)
        ? $"{site} · {LinkHost}"
        : LinkHost;

    public ImageSource? Favicon
    {
        get => _favicon;
        private set
        {
            if (SetProperty(ref _favicon, value))
            {
                OnPropertyChanged(nameof(HasFavicon));
            }
        }
    }

    public bool HasFavicon => _favicon is not null;

    public ImageSource? PreviewImage
    {
        get => _previewImage;
        private set
        {
            if (SetProperty(ref _previewImage, value))
            {
                OnPropertyChanged(nameof(HasPreviewImage));
            }
        }
    }

    public bool HasPreviewImage => _previewImage is not null;

    public bool IsFetching
    {
        get => _isFetching;
        private set
        {
            if (SetProperty(ref _isFetching, value))
            {
                OnPropertyChanged(nameof(ShowEmptyHint));
                OnPropertyChanged(nameof(HasReaderHint));
                OnPropertyChanged(nameof(ReaderHint));
                OnPropertyChanged(nameof(IsReaderLoading));
                ((RelayCommand)CancelFetchCommand).NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Why the last fetch failed (offline, timeout, HTTP error), shown on the card with a Retry button.</summary>
    public string? PreviewError
    {
        get => _previewError;
        private set
        {
            if (SetProperty(ref _previewError, value))
            {
                OnPropertyChanged(nameof(HasPreviewError));
                OnPropertyChanged(nameof(ShowEmptyHint));
            }
        }
    }

    public bool HasPreviewError => !string.IsNullOrWhiteSpace(_previewError);

    /// <summary>No preview yet and nothing in progress: the card offers "Fetch preview".</summary>
    public bool ShowEmptyHint => _preview is null && !IsFetching && !HasPreviewError;

    /// <summary>When the preview was fetched (tooltip of the Refresh button).</summary>
    public string RefreshToolTip => _preview is null
        ? "Fetch the page's title, description, icon and image (uses the network once)"
        : $"Fetched {_preview.FetchedAt.ToLocalTime():g}. Refresh fetches the page again.";

    // ---------------------------------------------------------------- the three views

    /// <summary>
    /// The view chosen for this card. A guest of a shared pad always has the summary: nothing is fetched on a guest's computer
    /// because of the owner's cards.
    /// </summary>
    public LinkView View => IsGuest ? LinkView.Summary : LinkViews.Of(Metadata);

    /// <summary>What the card shows now: a page that cannot be loaded gives way to its kept text, else to the summary.</summary>
    public LinkView ShownView => View != LinkView.Page || _pageProblem is null ? View : _readerText is null ? LinkView.Summary : LinkView.Reader;

    public bool ShowsPage => ShownView == LinkView.Page;

    public bool ShowsReader => ShownView == LinkView.Reader;

    public bool ShowsSummary => ShownView == LinkView.Summary;

    /// <summary>The site and address in one line, above the page and the reader.</summary>
    public string AddressLabel
    {
        get
        {
            if (!HttpUrl.TryParse(LinkTarget, assumeHttps: true, out Uri? uri))
            {
                return Url;
            }

            string address = WebUrlPolicy.Readable(uri.AbsoluteUri);
            return address[(address.IndexOf("://", StringComparison.Ordinal) + 3)..].TrimEnd('/');
        }
    }

    public string AddressToolTip => string.Join('\n', new[] { PageTitle, PageDescription, Url, "Click to open it in the browser." }.Where(t => !string.IsNullOrWhiteSpace(t)));

    public bool CanChooseView => !IsGuest;

    /// <summary>Why the page is not shown although it was chosen, in one line; null while it is.</summary>
    public string? PageProblem => View == LinkView.Page && _pageProblem is { } problem ? _readerText is null ? problem : $"{problem} This is its text from the last time." : null;

    public bool HasPageProblem => PageProblem is not null;

    /// <summary>The page's content as Markdown, or null.</summary>
    public string? ReaderText => _readerText;

    /// <summary>The same in short parts, of which only those on screen are laid out.</summary>
    public IReadOnlyList<string> ReaderParts { get; private set; } = [];

    /// <summary>The page's direction, for all of its parts: a table of numbers in an Arabic page is read from the right too.</summary>
    public FlowDirection ReaderDirection { get; private set; }

    public bool IsReaderLoading => ShowsReader && _readerText is null && (IsFetching || !_isReaderLooked) && CanOpenLink;

    /// <summary>What the reader says when it has nothing to read.</summary>
    public string? ReaderHint => _readerText is not null || !_isReaderLooked || IsFetching || HasPreviewError ? null
        : string.IsNullOrWhiteSpace(Url) ? "No address yet. Edit URL gives this card one."
        : _preview is null ? "The text of this page is not on this computer yet."
        : "This page has no text until its scripts have run. Choose Page once; then it can be read here too.";

    public bool HasReaderHint => ReaderHint is not null;

    /// <summary>Finds the file of a picture in the text (see <see cref="MarkdownView.Pictures"/>).</summary>
    public Func<string, CancellationToken, Task<string?>> ReaderPicture { get; }

    /// <summary>Goes up when the page is to be loaded again.</summary>
    public int Reload
    {
        get => _reload;
        private set => SetProperty(ref _reload, value);
    }

    /// <summary>The page is silent until the user turns its sound on; not saved.</summary>
    public bool IsSoundOn
    {
        get => _isSoundOn;
        set
        {
            if (SetProperty(ref _isSoundOn, value))
            {
                OnPropertyChanged(nameof(ShowsSoundButton));
            }
        }
    }

    /// <summary>Set by the page's control.</summary>
    public bool IsPagePlaying
    {
        get => _isPagePlaying;
        set
        {
            if (SetProperty(ref _isPagePlaying, value))
            {
                OnPropertyChanged(nameof(ShowsSoundButton));
            }
        }
    }

    public bool ShowsSoundButton => ShowsPage && (_isPagePlaying || _isSoundOn);

    private bool IsGuest => Host?.CreateActionContext().Board.IsGuestPad == true;

    private ILinkPreviewService? Previews => Host?.CreateActionContext().Board.LinkPreviews;

    /// <summary>Chooses the view (one undo step). Choosing the page again after it failed tries it again.</summary>
    public async Task SetViewAsync(LinkView view)
    {
        if (IsGuest)
        {
            return;
        }

        _pageProblem = null;
        if (LinkViews.Of(Metadata) != view)
        {
            await UpdateMetadataAsync(m => LinkViews.With(m, view));
        }

        NotifyView();
        if (view == LinkView.Reader)
        {
            await LookForReaderAsync();
            if (_readerText is null && !IsFetching)
            {
                await RefreshPreviewAsync();
            }
        }
    }

    /// <summary>Loads the page and its preview again.</summary>
    private Task RefreshAsync()
    {
        _pageProblem = null;
        Reload++;
        NotifyView();
        return RefreshPreviewAsync();
    }

    async Task<byte[]?> ICardPage.LastPictureAsync() =>
        Previews is { } previews && LinkTarget is { } url ? await Task.Run(() => previews.TryLoadPagePicture(url)) : null;

    void ICardPage.KeepPicture(byte[] picture)
    {
        if (Previews is { } previews && LinkTarget is { } url)
        {
            _ = Task.Run(() => previews.KeepPagePicture(url, picture));
        }
    }

    async void ICardPage.PageLoaded(string html, Uri address)
    {
        try
        {
            if (Previews is not { } previews || LinkTarget is not { } url)
            {
                return;
            }

            (string? text, string? title) = await Task.Run(() => (previews.KeepReader(url, html, address), LinkPageParser.Parse(html, address).Title));
            if (IsDisposed || url != LinkTarget)
            {
                return;
            }

            SetReader(text ?? _readerText);
            if (_preview is null)
            {
                await AdoptPageTitleAsync(title, null); // the site shows its page to browsers only
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The text of {Url} could not be kept.", Url);
        }
    }

    async void ICardPage.PageFailed(string reason)
    {
        try
        {
            string? url = LinkTarget;
            await LookForReaderAsync();
            if (!IsDisposed && url == LinkTarget)
            {
                _pageProblem = reason;
                NotifyView();
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The kept text of {Url} could not be read.", Url);
        }
    }

    private async Task LookForReaderAsync()
    {
        if (_readerText is null && Previews is { } previews && LinkTarget is { } url)
        {
            string? text = await Task.Run(() => previews.TryLoadReader(url));
            if (url == LinkTarget)
            {
                SetReader(text);
            }
        }

        _isReaderLooked = true;
        NotifyView();
    }

    private void SetReader(string? text)
    {
        if (text != _readerText)
        {
            _readerText = text;
            ReaderParts = Maswadda.Application.Elements.ReaderParts.Of(text);
            ReaderDirection = text is not null && ScriptDriftGuard.IsPrimarilyArabic(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            OnPropertyChanged(nameof(ReaderDirection));
            OnPropertyChanged(nameof(ReaderParts));
        }

        NotifyView();
    }

    /// <summary>The text and trouble of the page before; the page itself goes with the address.</summary>
    private void ForgetPage()
    {
        _pageProblem = null;
        _isReaderLooked = false;
        SetReader(null);
    }

    private Task<string?> LoadReaderPictureAsync(string picture, CancellationToken ct) =>
        Previews is { } previews && LinkTarget is { } url ? Task.Run(() => previews.ReaderPictureAsync(url, picture, ct), ct) : Task.FromResult<string?>(null);

    private void NotifyView()
    {
        OnPropertyChanged(nameof(View));
        OnPropertyChanged(nameof(ShownView));
        OnPropertyChanged(nameof(ShowsPage));
        OnPropertyChanged(nameof(ShowsReader));
        OnPropertyChanged(nameof(ShowsSummary));
        OnPropertyChanged(nameof(CanChooseView));
        OnPropertyChanged(nameof(PageProblem));
        OnPropertyChanged(nameof(HasPageProblem));
        OnPropertyChanged(nameof(ReaderText));
        OnPropertyChanged(nameof(ReaderHint));
        OnPropertyChanged(nameof(HasReaderHint));
        OnPropertyChanged(nameof(IsReaderLoading));
        OnPropertyChanged(nameof(ShowsSoundButton));
    }

    // ---------------------------------------------------------------- URL editing

    /// <summary>The URL being edited ("Edit URL"; Enter or leaving the box saves it, then the page is fetched).</summary>
    public string EditableUrl
    {
        get => _editableUrl;
        set => SetProperty(ref _editableUrl, value ?? string.Empty);
    }

    public override string ToMarkdown() =>
        string.IsNullOrWhiteSpace(Url) ? MarkdownBlocks.Heading(Title) : $"[{MarkdownBlocks.EscapeInline(Title)}]({Url.Trim()})";

    public override string ToPlainText() =>
        string.Join(' ', new[] { Title, Url, PageDescription }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public override ActionDescriptor? GetPrimaryAction(ElementActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ActionDescriptor("card.preview", "Browse in Popup Viewer", context.Board.PreviewPrimaryCommand);
    }

    public override void ApplyBoardSettings(ElementBoardSettings settings)
    {
        // Called when the card joins a board (and on settings changes): read the cached preview, never the network.
        EnsureCacheLoaded();
        NotifyView();
        if (View == LinkView.Reader)
        {
            _ = LookForReaderAsync();
        }
    }

    /// <summary>
    /// Fetches the page preview (only ever started by the user: creating the link, editing its URL, Refresh). Shows
    /// "Fetching…" with Cancel on the card; failures (offline, timeout, HTTP errors) are shown on the card.
    /// </summary>
    public async Task RefreshPreviewAsync(bool isNewLink = false)
    {
        ILinkPreviewService? service = Previews;
        if (service is null)
        {
            PreviewError = "Page previews are not available here.";
            return;
        }

        if (LinkTarget is not { } url)
        {
            PreviewError = NotAnAddress;
            return;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            PreviewError = "This card has no URL yet. Use Edit URL.";
            return;
        }

        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _fetchCts = cts;
        string? previousPageTitle = _preview?.Title;
        IsFetching = true;
        PreviewError = null;
        try
        {
            LinkPreview preview = await Task.Run(() => service.FetchAsync(url, cts.Token), cts.Token);
            if (!ReferenceEquals(_fetchCts, cts) || !string.Equals(url, LinkTarget, StringComparison.Ordinal))
            {
                return;
            }

            SetPreview(preview);
            await ReadReaderAgainAsync(service, url);
            await AdoptPageTitleAsync(preview.Title, previousPageTitle);
        }
        catch (LinkPreviewException ex) when (ex.Failure == LinkPreviewFailure.Cancelled)
        {
            // Cancelled by the user or replaced by a newer fetch.
        }
        catch (OperationCanceledException)
        {
            // Same as above.
        }
        catch (LinkPreviewException ex)
        {
            if (ReferenceEquals(_fetchCts, cts))
            {
                PreviewError = ex.Message;
                if (!isNewLink && !ShowsPage)
                {
                    Notifications.Publish("Link Preview", ex.Message, ToastSeverity.Warning);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Link preview for {Url} failed.", url);
            if (ReferenceEquals(_fetchCts, cts))
            {
                PreviewError = $"Couldn't save the preview: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_fetchCts, cts))
            {
                IsFetching = false;
                _fetchCts = null;
            }

            cts.Dispose();
        }
    }

    /// <summary>The fetch has kept the page's text anew.</summary>
    private async Task ReadReaderAgainAsync(ILinkPreviewService service, string url)
    {
        string? text = await Task.Run(() => service.TryLoadReader(url));
        if (url == LinkTarget)
        {
            _isReaderLooked = true;
            SetReader(text ?? _readerText);
        }
    }

    /// <summary>Saves an edited URL (Enter or leaving the box), then fetches the new page.</summary>
    public override async Task CommitEditsAsync()
    {
        if (!IsEditing)
        {
            await base.CommitEditsAsync();
            return;
        }

        string typed = EditableUrl.Trim();
        bool changed = typed.Length > 0 && !string.Equals(typed, Url, StringComparison.Ordinal) && TrySetUrl(typed, "Edit URL");
        EditableUrl = Url;
        await base.CommitEditsAsync();
        if (changed)
        {
            ClearPreview();
            await RefreshPreviewAsync();
        }
    }

    /// <summary>
    /// Points the card at <paramref name="url"/> (e.g. "Save URL to Card" from the popup browser), saves it and fetches
    /// the new page. Returns false (with a toast) when it is not an http(s) address.
    /// </summary>
    public async Task<bool> ChangeUrlAsync(string url)
    {
        if (string.Equals(url?.Trim(), Url, StringComparison.Ordinal) || !TrySetUrl(url ?? string.Empty, "Save URL to Card"))
        {
            return false;
        }

        EditableUrl = Url;
        if (Host is not null)
        {
            await Host.CommitElementEditAsync(this);
        }

        ClearPreview();
        await RefreshPreviewAsync();
        return true;
    }

    private bool TrySetUrl(string typed, string action)
    {
        if (HttpUrl.TryParse(Filled(typed.Trim()), assumeHttps: true, out Uri? uri))
        {
            // An address with {{names}} is kept as typed: the names are filled in each time it is opened.
            TextContent = VariableSyntax.Names(typed).Count > 0 ? typed.Trim() : uri.AbsoluteUri;
            return true;
        }

        Notifications.Publish(action, $"\"{typed.Trim()}\" is not a web address (http or https). The link was not changed.", ToastSeverity.Warning);
        return false;
    }

    public override bool CanFormat => true;

    protected override TidyResult Tidy(string text) => new(text.Trim());

    protected override string ContentName => "its address and page preview";

    protected override void StopWork()
    {
        base.StopWork();
        _fetchCts?.Cancel();
        _fetchCts = null;
        IsFetching = false;
        PreviewError = null;
        ClearPreview();
        _cacheChecked = false;
        IsSoundOn = false;
        ForgetPage();
    }

    /// <summary>Keeps a typed address without fetching its page.</summary>
    internal override async Task CommitTypedAsync()
    {
        if (IsEditing)
        {
            IsEditing = false;
            if (EditableUrl.Trim() is { Length: > 0 } typed && typed != Url && TrySetUrl(typed, "Edit URL"))
            {
                StopWork();
            }

            EditableUrl = Url;
        }

        await base.CommitTypedAsync();
    }

    protected override void ContributeActions(ActionList actions, ElementActionContext context)
    {
        base.ContributeActions(actions, context);
        const ActionPlacement Everywhere = ActionPlacement.Popover | ActionPlacement.ContextMenu | ActionPlacement.CommandPalette;
        actions.Add("card.edit", "Edit URL", EditUrlCommand, ActionGroups.Open, 10, Everywhere, iconKey: "IconEdit",
            toolTip: "Change the address; the page preview is fetched again");
        if (CanOpenLink)
        {
            actions.Add("card.openExternal", "Open in Browser", context.Board.OpenPrimaryExternalCommand, ActionGroups.Open, 30, Everywhere,
                iconKey: "IconExternal");
        }

        actions.Add(new ActionDescriptor("link.refresh", IsFetching ? "Fetching Preview…" : "Refresh Preview", RefreshPreviewCommand)
        {
            Group = ActionGroups.Element,
            Order = 0,
            Placement = Everywhere,
            IsEnabled = !IsFetching,
            ToolTip = RefreshToolTip
        });
        actions.Add(new ActionDescriptor("link.view", "Show")
        {
            Group = ActionGroups.Element,
            Order = 10,
            Placement = ActionPlacement.ContextMenu | ActionPlacement.CommandPalette,
            ToolTip = "The page itself, its text to read, or its title and picture; the same as the switch on the card",
            Children =
            [
                ViewChoice(LinkView.Page, "Page", "The page itself; select the card to scroll and click in it"),
                ViewChoice(LinkView.Reader, "Reader", "The page's text, tables and pictures in this card's look"),
                ViewChoice(LinkView.Summary, "Summary", "The page's title, description and picture")
            ]
        });

        ActionDescriptor ViewChoice(LinkView view, string label, string toolTip) =>
            new($"link.view.{label.ToLowerInvariant()}", label, SetViewCommand, label) { IsChecked = View == view, ToolTip = toolTip };
    }

    /// <summary>The address may be another one now. The page is fetched again only when the user asks for it.</summary>
    protected override void OnVariablesChanged() => NotifyAddress();

    private void NotifyAddress()
    {
        OnPropertyChanged(nameof(LinkTarget));
        OnPropertyChanged(nameof(LinkHost));
        OnPropertyChanged(nameof(SiteLabel));
        OnPropertyChanged(nameof(AddressLabel));
        OnPropertyChanged(nameof(AddressToolTip));
    }

    protected override void OnTextContentChanged()
    {
        base.OnTextContentChanged();
        ForgetPage();
        OnPropertyChanged(nameof(Url));
        NotifyAddress();
        OnPropertyChanged(nameof(CanOpenLink));
        if (!IsEditing)
        {
            EditableUrl = Url;
        }
    }

    protected override void OnMetadataChanged()
    {
        NotifyView();
        LookForReaderIfShown();
    }

    private void LookForReaderIfShown()
    {
        if (View == LinkView.Reader && !_isReaderLooked && Host is not null)
        {
            _ = LookForReaderAsync();
        }
    }

    protected override void OnModelRefreshed()
    {
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageDirection));

        // Undo gave a cleared card its address back.
        EnsureCacheLoaded();
        LookForReaderIfShown();
    }

    protected override void LoadElementData() => EditableUrl = Url;

    protected override void OnDisposing()
    {
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        _fetchCts = null;
    }

    private void BeginEditUrl()
    {
        if (Host is not null && !IsSelected)
        {
            Host.SelectElement(this);
        }

        EditableUrl = Url;
        IsEditing = true;
    }

    private void CancelFetch() => _fetchCts?.Cancel();

    private void EnsureCacheLoaded()
    {
        if (_cacheChecked || string.IsNullOrWhiteSpace(Url))
        {
            return;
        }

        _cacheChecked = true;
        if (Host?.CreateActionContext().Board.LinkPreviews is { } previews)
        {
            _ = LoadCacheAsync(previews, LinkTarget ?? Url);
        }
    }

    private async Task LoadCacheAsync(ILinkPreviewService previews, string address)
    {
        LinkPreview? cached = await Task.Run(() => previews.TryLoadCached(address));

        // Nothing newer came meanwhile, and the card still shows this address.
        if (cached is not null && !IsDisposed && _preview is null && address == (LinkTarget ?? Url))
        {
            SetPreview(cached);
        }
    }

    private void SetPreview(LinkPreview preview)
    {
        _preview = preview;
        PreviewError = null;
        NotifyPreviewChanged();
        LoadImagesAsync(preview);
    }

    private void ClearPreview()
    {
        _preview = null;
        Favicon = null;
        PreviewImage = null;
        NotifyPreviewChanged();
    }

    private void NotifyPreviewChanged()
    {
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageDescription));
        OnPropertyChanged(nameof(HasDescription));
        OnPropertyChanged(nameof(PageDirection));
        OnPropertyChanged(nameof(AddressToolTip));
        OnPropertyChanged(nameof(HasReaderHint));
        OnPropertyChanged(nameof(ReaderHint));
        OnPropertyChanged(nameof(SiteLabel));
        OnPropertyChanged(nameof(ShowEmptyHint));
        OnPropertyChanged(nameof(RefreshToolTip));
    }

    /// <summary>
    /// The card title follows the page title while the user has not renamed the card (it still shows the host, the
    /// URL, the element name or the previous page title).
    /// </summary>
    private async Task AdoptPageTitleAsync(string? pageTitle, string? previousPageTitle)
    {
        if (string.IsNullOrWhiteSpace(pageTitle) || string.Equals(Title, pageTitle, StringComparison.Ordinal))
        {
            return;
        }

        string current = Title.Trim();
        bool automatic = current.Length == 0 ||
            string.Equals(current, LinkHost, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(current, Url.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(current, Definition.DisplayName, StringComparison.OrdinalIgnoreCase) ||
            (previousPageTitle is not null && string.Equals(current, previousPageTitle, StringComparison.Ordinal));
        if (!automatic)
        {
            return;
        }

        Title = pageTitle;
        if (Host is not null)
        {
            await Host.SaveElementTitleAsync(this);
        }
    }

    private void LoadImagesAsync(LinkPreview preview)
    {
        string? faviconPath = preview.FaviconFile;
        string? imagePath = preview.ImageFile;
        _ = Task.Run(async () =>
        {
            ImageSource? favicon = faviconPath is null ? null : MarkdownPicture.Decode(faviconPath, 64);
            ImageSource? image = imagePath is null ? null : MarkdownPicture.Decode(imagePath, PictureWidth);
            try
            {
                await DeliveryBus.RunOnUiAsync(() =>
                {
                    if (!IsDisposed && ReferenceEquals(_preview, preview))
                    {
                        Favicon = favicon;
                        PreviewImage = image;
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Disposed while decoding.
            }
        });
    }
}
