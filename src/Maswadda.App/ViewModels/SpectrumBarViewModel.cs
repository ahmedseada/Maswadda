namespace Maswadda.App.ViewModels;

/// <summary>Single bar of an audio waveform (audio cards and the preview scrubber).</summary>
public sealed class SpectrumBarViewModel : ObservableObject
{
    private bool _isActive;

    public SpectrumBarViewModel(double height)
    {
        Height = height;
    }

    public double Height { get; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}
