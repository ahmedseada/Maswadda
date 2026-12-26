using System.IO;
using System.Windows.Media;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Models;
using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Video with first-frame poster and caption; playback, subtitles and transcripts live in the preview.</summary>
public sealed class VideoElementDefinition : FileElementDefinition
{
    public override CanvasItemType Type => CanvasItemType.Video;
    public override string DisplayName => "Video";
    public override string? SettingsKey => nameof(AppSettings.AutoPlayMediaInPreview);
    public override IReadOnlyList<string> OtherNames => ["movie", "clip", "film", "فيديو", "مقطع"];
    public override string BadgeColor => "#7C3AED";
    public override string IconKey => "IconPreview";
    public override int SliderOrder => 20;
    public override MediaFit? DefaultMediaFit => MediaFit.Cover;
    public override string? ResourceDictionaryPath => "Elements/Files/VideoElement.xaml";

    protected override CanvasItemViewModel Create(CanvasItem model, ElementServices services) =>
        new VideoElementViewModel(this, model, services);
}

public sealed class VideoElementViewModel : FileElementViewModel
{
    private const int PosterDecodeWidth = 480;

    public VideoElementViewModel(ElementDefinition definition, CanvasItem model, ElementServices services)
        : base(definition, model, services)
    {
    }

    public bool HasVideoPoster => HasThumbnail;

    public bool IsVideoWithoutPoster => !HasThumbnail;

    /// <summary>The preview plays the video with subtitles and transcript tools.</summary>
    public override bool UsesSpecializedPreview => true;

    protected override bool LoadsThumbnail => true;

    protected override ImageSource? DecodeThumbnail(string path) =>
        File.Exists(path) ? VideoThumbnailExtractor.TryExtractPoster(path, PosterDecodeWidth, 300) : null;

    protected override void OnThumbnailChanged()
    {
        OnPropertyChanged(nameof(HasVideoPoster));
        OnPropertyChanged(nameof(IsVideoWithoutPoster));
    }
}
