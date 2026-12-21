namespace Maswadda.Domain.ValueObjects;

/// <summary>Saved pan and zoom state for a scratchpad board.</summary>
public readonly record struct ViewportState(double PanX, double PanY, double Zoom)
{
    public const double MinZoom = 0.15;
    public const double MaxZoom = 4.0;

    public static readonly ViewportState Default = new(0.0, 0.0, 1.0);

    /// <summary>Creates a clamped viewport state.</summary>
    public static ViewportState Create(double panX, double panY, double zoom)
    {
        double safePanX = double.IsFinite(panX) ? panX : 0.0;
        double safePanY = double.IsFinite(panY) ? panY : 0.0;
        double safeZoom = double.IsFinite(zoom) ? Math.Clamp(zoom, MinZoom, MaxZoom) : 1.0;
        return new ViewportState(safePanX, safePanY, safeZoom);
    }
}
