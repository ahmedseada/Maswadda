using System.IO;
using Maswadda.App.ViewModels;
using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;

namespace Maswadda.App.Giphy;

/// <summary>One result in the picker grid; its animated preview is downloaded only when the tile scrolls into view.</summary>
public sealed class GiphyTileViewModel : ObservableObject
{
    private Stream? _previewStream;
    private bool _isLoading;
    private bool _hasFailed;
    private int _loadStarted;

    public GiphyTileViewModel(GiphyItem item)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        Preview = GiphyRenditionSelector.SelectPreview(item);
    }

    public GiphyItem Item { get; }

    public GiphyRendition? Preview { get; }

    public string Title => Item.DisplayTitle;

    public bool IsSticker => Item.Kind == GiphyMediaKind.Sticker;

    public bool IsVideo => Item.Kind == GiphyMediaKind.VideoSticker;

    /// <summary>Corner badge: clips have sound, other video stickers are silent MP4s.</summary>
    public string? Badge => Item.Kind switch
    {
        GiphyMediaKind.VideoSticker when Item.HasSound => "🔊 clip",
        GiphyMediaKind.VideoSticker => "MP4",
        _ => null
    };

    public bool HasBadge => Badge is not null;

    public string ToolTip
    {
        get
        {
            string by = string.IsNullOrWhiteSpace(Item.Username) ? string.Empty : $"\nby @{Item.Username}";
            string rating = string.IsNullOrWhiteSpace(Item.Rating) ? string.Empty : $" · rated {Item.Rating.ToUpperInvariant()}";
            return $"{Title}{by}{rating}\nEnter or double-click to insert as {GiphyMediaKinds.DisplayName(Item.Kind)}";
        }
    }

    /// <summary>The downloaded preview GIF, bound to XamlAnimatedGif's SourceStream.</summary>
    public Stream? PreviewStream
    {
        get => _previewStream;
        private set
        {
            if (SetProperty(ref _previewStream, value))
            {
                OnPropertyChanged(nameof(HasPreview));
            }
        }
    }

    public bool HasPreview => PreviewStream is not null;

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool HasFailed
    {
        get => _hasFailed;
        private set => SetProperty(ref _hasFailed, value);
    }

    /// <summary>Downloads the preview once (later calls return immediately), at most <paramref name="gate"/> at a time.</summary>
    public async Task EnsurePreviewAsync(IGiphyClient client, SemaphoreSlim gate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(gate);
        if (Preview is null)
        {
            HasFailed = true;
            return;
        }

        if (Interlocked.Exchange(ref _loadStarted, 1) == 1)
        {
            return;
        }

        IsLoading = true;
        bool entered = false;
        try
        {
            await gate.WaitAsync(ct);
            entered = true;
            GiphyResult<byte[]> result = await client.DownloadAsync(Preview.Url, GiphyRenditionSelector.MaxPreviewBytes * 2, ct);
            if (result.IsSuccess)
            {
                PreviewStream = new MemoryStream(result.Value!, writable: false);
            }
            else
            {
                HasFailed = true;
            }
        }
        catch (OperationCanceledException)
        {
            Interlocked.Exchange(ref _loadStarted, 0);
        }
        finally
        {
            if (entered)
            {
                gate.Release();
            }

            IsLoading = false;
        }
    }
}
