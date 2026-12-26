using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;

namespace Maswadda.App.Elements;

/// <summary>One entry of a Clipboard Shelf. Its picture is read in the background when the row is first drawn.</summary>
public sealed class ShelfRow : ObservableObject
{
    public static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(1.2);

    private const int ThumbnailHeight = 60; // drawn at 30, sharp on a dense screen
    private const int LongestShown = 300;

    // Few at a time, whatever the number of rows.
    private static readonly SemaphoreSlim Decoding = new(2, 2);

    private readonly ShelfEntry _entry;
    private ImageSource? _thumbnail;
    private bool _isAskedFor;
    private bool _isLoading;
    private bool _isMissing;
    private bool _isCopied;
    private int _copies;

    internal ShelfRow(ClipboardShelfElementViewModel shelf, ShelfEntry entry)
    {
        Shelf = shelf;
        _entry = entry;
        ReadOnlySpan<char> start = entry.Text.AsSpan().TrimStart();
        ShownText = (start.Length > LongestShown ? start[..LongestShown] : start).ToString().ReplaceLineEndings(" ").Trim();
        TextDirection = !IsLink && TextDirectionRules.DetectRightToLeft(null, ShownText) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        CopyCommand = shelf.RowCommand(CopyAsync, "Copy from the Shelf");
        RemoveCommand = shelf.RowCommand(() => shelf.RemoveAsync(this), "Remove from the Shelf");
        MoveUpCommand = shelf.RowCommand(() => shelf.MoveAsync(this, -1), "Reorder the Shelf");
        MoveDownCommand = shelf.RowCommand(() => shelf.MoveAsync(this, 1), "Reorder the Shelf");
    }

    internal ClipboardShelfElementViewModel Shelf { get; }

    public string Id => _entry.Id;

    public string Text => _entry.Text;

    public string? File => _entry.File;

    public bool IsPicture => _entry.Kind == ShelfEntryKind.Picture;

    public bool IsLink => _entry.Kind == ShelfEntryKind.Link;

    /// <summary>The beginning on one line.</summary>
    public string ShownText { get; }

    public FlowDirection TextDirection { get; }

    public string ToolTip => _isMissing ? "The file of this picture is gone" : "Copy: " + (Text.Length > 600 ? Text[..600] + "…" : Text);

    public ICommand CopyCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand MoveUpCommand { get; }

    public ICommand MoveDownCommand { get; }

    public bool IsCopied
    {
        get => _isCopied;
        private set => SetProperty(ref _isCopied, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>The picture, small; asking for it starts the reading.</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (IsPicture && !_isAskedFor)
            {
                _isAskedFor = true;
                Loading = LoadAsync();
            }

            return _thumbnail;
        }
    }

    /// <summary>The reading of the picture, for tests.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    internal bool Shows(ShelfEntry entry) => entry.Id == Id && entry.Kind == _entry.Kind && entry.Text == Text && entry.File == File;

    private async Task LoadAsync()
    {
        IsLoading = true;
        string path = Shelf.PathOf(this);
        await Decoding.WaitAsync();
        try
        {
            _thumbnail = await Task.Run(() => Decode(path));
        }
        finally
        {
            Decoding.Release();
        }

        _isMissing = _thumbnail is null;
        IsLoading = false;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(ToolTip));
    }

    private static BitmapImage? Decode(string path)
    {
        try
        {
            using FileStream stream = ImageElementViewModel.OpenPicture(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelHeight = ThumbnailHeight;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private async Task CopyAsync()
    {
        if (!Shelf.Copy(this))
        {
            return;
        }

        int copy = ++_copies;
        IsCopied = true;
        _ = HideSignAsync(copy);
        await Task.CompletedTask;
    }

    private async Task HideSignAsync(int copy)
    {
        await Task.Delay(CopiedFor);
        if (copy == _copies)
        {
            IsCopied = false;
        }
    }
}
