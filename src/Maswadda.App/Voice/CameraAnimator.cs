using System.Windows;
using System.Windows.Media;
using Maswadda.App.ViewModels;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Voice;

/// <summary>A camera position: pan and zoom of the board view.</summary>
public readonly record struct CameraView(double PanX, double PanY, double Zoom);

/// <summary>
/// Smooth camera moves for the narrated tour: eases the board view from where it is to a card (centre moves linearly in
/// world space, zoom changes geometrically, ease-in-out), frame by frame on <see cref="CompositionTarget.Rendering"/>.
/// The tour's moves are not saved as the pad's view.
/// </summary>
public sealed class CameraAnimator
{
    private readonly BoardViewModel _board;
    private int _generation;

    public CameraAnimator(BoardViewModel board)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
    }

    public CameraView Current => new(_board.PanX, _board.PanY, _board.Zoom);

    /// <summary>The view that shows <paramref name="world"/> centred with padding, zoom kept between the limits.</summary>
    public static CameraView Frame(Rect world, Size viewport, double padding = 96, double minZoom = 0.45, double maxZoom = 1.35)
    {
        double width = Math.Max(1, world.Width);
        double height = Math.Max(1, world.Height);
        double usableW = Math.Max(120, viewport.Width - (padding * 2));
        double usableH = Math.Max(120, viewport.Height - (padding * 2) - 150); // room for the tour bar
        double zoom = Math.Clamp(Math.Min(usableW / width, usableH / height), Math.Max(minZoom, ViewportState.MinZoom), Math.Min(maxZoom, ViewportState.MaxZoom));
        double centerX = world.X + (width / 2);
        double centerY = world.Y + (height / 2);
        return new CameraView((viewport.Width / 2) - (centerX * zoom), ((viewport.Height - 150) / 2) - (centerY * zoom), zoom);
    }

    /// <summary>The camera between <paramref name="from"/> and <paramref name="to"/> at <paramref name="t"/> (0–1, already eased).</summary>
    public static CameraView Interpolate(CameraView from, CameraView to, Size viewport, double t)
    {
        double cx = viewport.Width / 2;
        double cy = viewport.Height / 2;
        double z0 = Math.Max(ViewportState.MinZoom, from.Zoom);
        double z1 = Math.Max(ViewportState.MinZoom, to.Zoom);
        double startX = (cx - from.PanX) / z0;
        double startY = (cy - from.PanY) / z0;
        double endX = (cx - to.PanX) / z1;
        double endY = (cy - to.PanY) / z1;
        double zoom = Math.Exp(Math.Log(z0) + ((Math.Log(z1) - Math.Log(z0)) * t));
        double worldX = startX + ((endX - startX) * t);
        double worldY = startY + ((endY - startY) * t);
        return new CameraView(cx - (worldX * zoom), cy - (worldY * zoom), zoom);
    }

    public static double EaseInOut(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5 ? 4 * t * t * t : 1 - (Math.Pow((-2 * t) + 2, 3) / 2);
    }

    /// <summary>Animates to <paramref name="target"/> over <paramref name="duration"/>; a newer move or cancellation ends it.</summary>
    public Task AnimateToAsync(CameraView target, Size viewport, TimeSpan duration, CancellationToken ct)
    {
        int generation = ++_generation;
        CameraView from = Current;
        if (duration <= TimeSpan.Zero || viewport.Width <= 0 || viewport.Height <= 0)
        {
            _board.ApplyViewport(target.PanX, target.PanY, target.Zoom, persist: false);
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DateTime start = DateTime.UtcNow;

        void OnRendering(object? sender, EventArgs e)
        {
            if (ct.IsCancellationRequested || generation != _generation)
            {
                CompositionTarget.Rendering -= OnRendering;
                tcs.TrySetResult();
                return;
            }

            double t = (DateTime.UtcNow - start).TotalMilliseconds / duration.TotalMilliseconds;
            CameraView view = t >= 1 ? target : Interpolate(from, target, viewport, EaseInOut(t));
            _board.ApplyViewport(view.PanX, view.PanY, view.Zoom, persist: false);
            if (t >= 1)
            {
                CompositionTarget.Rendering -= OnRendering;
                tcs.TrySetResult();
            }
        }

        CompositionTarget.Rendering += OnRendering;
        return tcs.Task;
    }

    /// <summary>Stops any running move where it is.</summary>
    public void Cancel() => _generation++;
}
