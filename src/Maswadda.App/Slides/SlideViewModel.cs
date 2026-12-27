using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Services;
using Maswadda.Application.Slides;

namespace Maswadda.App.Slides;

/// <summary>A card of a slide, to go to.</summary>
public sealed record SlideCardLink(Guid Id, string Title);

/// <summary>One slide in the window and on the screen; the first one is the title slide, which has only its title.</summary>
public sealed class SlideViewModel : ObservableObject
{
    private readonly SlidesPad _pad;
    private string _title;
    private string _pointsText;
    private int _number;
    private IReadOnlyList<SlideVisual> _visuals = [];

    public SlideViewModel(SlidesPad pad, Slide slide, bool isTitle = false)
    {
        ArgumentNullException.ThrowIfNull(slide);
        _pad = pad ?? throw new ArgumentNullException(nameof(pad));
        IsTitle = isTitle;
        _title = slide.Title;
        _pointsText = string.Join('\n', slide.Points);
        Links = [.. slide.Cards.Select(pad.Find).OfType<SlideSource>().Select(s => new SlideCardLink(s.Card.Id, s.Card.Title))];
        Loading = LoadAsync();
    }

    public bool IsTitle { get; }

    /// <summary>Counted from 1; the title slide is the first.</summary>
    public int Number
    {
        get => _number;
        set => SetProperty(ref _number, value);
    }

    public string Title
    {
        get => _title;
        set
        {
            if (SetProperty(ref _title, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Direction));
                OnPropertyChanged(nameof(ListTitle));
            }
        }
    }

    public string ListTitle => string.IsNullOrWhiteSpace(Title) ? "Untitled" : Title;

    /// <summary>One point on each line.</summary>
    public string PointsText
    {
        get => _pointsText;
        set
        {
            if (SetProperty(ref _pointsText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(Points));
                OnPropertyChanged(nameof(Direction));
            }
        }
    }

    public IReadOnlyList<string> Points => [.. PointsText.ReplaceLineEndings("\n").Split('\n').Select(p => p.Trim()).Where(p => p.Length > 0)];

    /// <summary>The cards it is made from that are still on the pad.</summary>
    public IReadOnlyList<SlideCardLink> Links { get; }

    /// <summary>The pictures and code of its cards, two at most.</summary>
    public IReadOnlyList<SlideVisual> Visuals
    {
        get => _visuals;
        private set
        {
            if (SetProperty(ref _visuals, value))
            {
                OnPropertyChanged(nameof(HasVisuals));
            }
        }
    }

    public bool HasVisuals => Visuals.Count > 0;

    public FlowDirection Direction => ScriptDriftGuard.IsPrimarilyArabic($"{Title}\n{PointsText}") ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>Ends when the pictures are there; for tests.</summary>
    public Task Loading { get; }

    public Slide ToSlide() => new(Title.Trim(), Points, [.. Links.Select(l => l.Id)]);

    private async Task LoadAsync()
    {
        SlideSource[] sources = [.. Links.Select(l => _pad.Find(l.Id)).OfType<SlideSource>().Where(s => s.PictureFile is not null || s.Code is not null).OrderBy(s => s.PictureFile is null).Take(2)];
        if (sources.Length > 0)
        {
            Visuals = await Task.Run(() => sources.Select(SlideVisual.Load).OfType<SlideVisual>().ToArray());
        }
    }
}
