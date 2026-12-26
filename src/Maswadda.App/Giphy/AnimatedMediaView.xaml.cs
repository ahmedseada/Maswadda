using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using XamlAnimatedGif;
using Maswadda.App.Services;

namespace Maswadda.App.Giphy;

/// <summary>
/// Card body for GIF, Sticker and Video sticker elements. GIFs animate with XamlAnimatedGif (streamed frames, correct
/// transparency); MP4s loop in a muted <see cref="System.Windows.Controls.MediaElement"/>; PNG/JPEG/WebP show still.
/// Playback stops while the card is hidden (folded, off-screen pad) and the decoder is released when unloaded.
/// </summary>
public partial class AnimatedMediaView : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath), typeof(string), typeof(AnimatedMediaView), new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty HasSoundProperty = DependencyProperty.Register(
        nameof(HasSound), typeof(bool), typeof(AnimatedMediaView), new PropertyMetadata(false, OnSoundChanged));

    public static readonly DependencyProperty ShowControlsOnHoverProperty = DependencyProperty.Register(
        nameof(ShowControlsOnHover), typeof(bool), typeof(AnimatedMediaView), new PropertyMetadata(true));

    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(
        nameof(Stretch), typeof(Stretch), typeof(AnimatedMediaView), new PropertyMetadata(Stretch.Uniform));

    private MediaKind _kind = MediaKind.None;
    private string? _loadedPath;
    private bool _userPaused;
    private bool _isMuted = true;

    public AnimatedMediaView()
    {
        InitializeComponent();
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Release();
        IsVisibleChanged += OnIsVisibleChanged;
        MouseEnter += (_, _) => UpdateHoverControls(true);
        MouseLeave += (_, _) => UpdateHoverControls(false);
        VideoPlayer.MediaEnded += OnVideoEnded;
        VideoPlayer.MediaFailed += (_, _) => ShowMissing("This video could not be played (codec missing?).");
        AnimationBehavior.AddErrorHandler(GifImage, (_, _) => ShowMissing("This GIF could not be decoded."));
    }

    private enum MediaKind
    {
        None,
        AnimatedGif,
        Video,
        Still
    }

    /// <summary>Absolute path of the vault file to show.</summary>
    public string? FilePath
    {
        get => (string?)GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    /// <summary>True for GIPHY Clips: shows the mute toggle (videos always start muted).</summary>
    public bool HasSound
    {
        get => (bool)GetValue(HasSoundProperty);
        set => SetValue(HasSoundProperty, value);
    }

    /// <summary>Uniform shows the whole picture, UniformToFill fills the view; a change does not restart what plays.</summary>
    public Stretch Stretch
    {
        get => (Stretch)GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    public bool ShowControlsOnHover
    {
        get => (bool)GetValue(ShowControlsOnHoverProperty);
        set => SetValue(ShowControlsOnHoverProperty, value);
    }

    /// <summary>True while the media is playing (false when paused by the user, hidden, or a still image).</summary>
    public bool IsPlaying => _kind is MediaKind.AnimatedGif or MediaKind.Video && !_userPaused && IsVisible;

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((AnimatedMediaView)d).Reload();

    private static void OnSoundChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((AnimatedMediaView)d).UpdateHoverControls(((AnimatedMediaView)d).IsMouseOver);

    private void Reload()
    {
        if (!IsLoaded)
        {
            return;
        }

        string? path = FilePath;
        if (string.Equals(path, _loadedPath, StringComparison.OrdinalIgnoreCase) && _kind != MediaKind.None)
        {
            ResumeIfAllowed();
            return;
        }

        Release();
        _loadedPath = path;
        if (string.IsNullOrWhiteSpace(path) || !QuickDisk.FileExists(path))
        {
            ShowMissing("Media file is missing from the vault");
            return;
        }

        MissingText.Visibility = Visibility.Collapsed;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        switch (extension)
        {
            case ".gif":
                _kind = MediaKind.AnimatedGif;
                GifImage.Visibility = Visibility.Visible;
                AnimationBehavior.SetRepeatBehavior(GifImage, RepeatBehavior.Forever);
                AnimationBehavior.SetAutoStart(GifImage, !_userPaused && IsVisible);
                AnimationBehavior.SetSourceUri(GifImage, new Uri(path, UriKind.Absolute));
                break;
            case ".mp4":
            case ".webm":
            case ".mov":
                _kind = MediaKind.Video;
                VideoPlayer.Visibility = Visibility.Visible;
                VideoPlayer.IsMuted = _isMuted;
                VideoPlayer.Source = new Uri(path, UriKind.Absolute);
                if (!_userPaused && IsVisible)
                {
                    VideoPlayer.Play();
                }

                break;
            default:
                _kind = MediaKind.Still;
                GifImage.Visibility = Visibility.Visible;
                GifImage.Source = LoadStill(path);
                break;
        }

        UpdatePlayPauseGlyph();
        UpdateHoverControls(IsMouseOver);
    }

    private static BitmapImage? LoadStill(string path)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelWidth = 640;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private void Release()
    {
        switch (_kind)
        {
            case MediaKind.AnimatedGif:
                AnimationBehavior.SetSourceUri(GifImage, null);
                break;
            case MediaKind.Video:
                VideoPlayer.Stop();
                VideoPlayer.Close();
                VideoPlayer.Source = null;
                break;
            case MediaKind.Still:
                GifImage.Source = null;
                break;
        }

        _kind = MediaKind.None;
        _loadedPath = null;
        GifImage.Visibility = Visibility.Collapsed;
        VideoPlayer.Visibility = Visibility.Collapsed;
    }

    private void ShowMissing(string message)
    {
        MissingText.Text = message;
        MissingText.Visibility = Visibility.Visible;
        GifImage.Visibility = Visibility.Collapsed;
        VideoPlayer.Visibility = Visibility.Collapsed;
        HoverControls.Visibility = Visibility.Collapsed;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            ResumeIfAllowed();
        }
        else
        {
            PauseMedia();
        }
    }

    private void ResumeIfAllowed()
    {
        if (_userPaused || !IsVisible)
        {
            return;
        }

        switch (_kind)
        {
            case MediaKind.AnimatedGif:
                AnimationBehavior.GetAnimator(GifImage)?.Play();
                break;
            case MediaKind.Video:
                VideoPlayer.Play();
                break;
        }
    }

    private void PauseMedia()
    {
        switch (_kind)
        {
            case MediaKind.AnimatedGif:
                AnimationBehavior.GetAnimator(GifImage)?.Pause();
                break;
            case MediaKind.Video:
                VideoPlayer.Pause();
                break;
        }
    }

    private void OnVideoEnded(object sender, RoutedEventArgs e)
    {
        VideoPlayer.Position = TimeSpan.Zero;
        if (!_userPaused && IsVisible)
        {
            VideoPlayer.Play();
        }
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        _userPaused = !_userPaused;
        if (_userPaused)
        {
            PauseMedia();
        }
        else
        {
            ResumeIfAllowed();
        }

        UpdatePlayPauseGlyph();
        e.Handled = true;
    }

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        _isMuted = !_isMuted;
        VideoPlayer.IsMuted = _isMuted;
        MuteGlyph.Text = _isMuted ? "\uE74F" : "\uE767";
        MuteButton.ToolTip = _isMuted ? "Unmute" : "Mute";
        e.Handled = true;
    }

    private void UpdatePlayPauseGlyph()
    {
        PlayPauseGlyph.Text = _userPaused ? "\uE768" : "\uE769";
        PlayPauseButton.ToolTip = _userPaused ? "Play (loops)" : "Pause";
    }

    private void UpdateHoverControls(bool hovered)
    {
        bool animated = _kind is MediaKind.AnimatedGif or MediaKind.Video;
        HoverControls.Visibility = hovered && animated && ShowControlsOnHover ? Visibility.Visible : Visibility.Collapsed;
        MuteButton.Visibility = _kind == MediaKind.Video && HasSound ? Visibility.Visible : Visibility.Collapsed;
    }
}
