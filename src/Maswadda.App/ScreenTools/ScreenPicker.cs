using System.Windows.Media;
using Maswadda.Application.Elements;

namespace Maswadda.App.ScreenTools;

public enum ScreenPickKind
{
    /// <summary>A distance: it can be measured again and again until the user ends it.</summary>
    Measure = 0,

    /// <summary>An area: the first one that is dragged is taken.</summary>
    Area = 1
}

/// <summary>Lets the user drag over the screen.</summary>
public interface IScreenPicker
{
    /// <summary>Null when the user marked nothing or gave up.</summary>
    Task<PixelLine?> PickAsync(ScreenPickKind kind, CancellationToken ct = default);
}

/// <summary>
/// One nearly invisible window over all screens takes the mouse and the keys. It never looks at what is on the screen. Escape, the
/// right button and another program that comes to the front end it, so the screen can never stay taken.
/// </summary>
public sealed class ScreenPicker : IScreenPicker
{
    private Session? _open;

    /// <summary>What the user marks now, for tests.</summary>
    public Session? Open => _open;

    public async Task<PixelLine?> PickAsync(ScreenPickKind kind, CancellationToken ct = default)
    {
        if (_open is not null || ct.IsCancellationRequested)
        {
            return null;
        }

        using var session = new Session(kind);
        _open = session;
        try
        {
            session.Show();
            await using CancellationTokenRegistration stop = ct.Register(session.Cancel);
            return await session.Picked;
        }
        finally
        {
            _open = null;
        }
    }

    public sealed class Session : IDisposable
    {
        private const int Thickness = 2;

        private static readonly Color Line = Color.FromRgb(0xEF, 0x44, 0x44);

        private readonly TaskCompletionSource<PixelLine?> _picked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ScreenPickKind _kind;
        private readonly PixelRect _screens;
        private readonly ScreenDrag _drag;
        private readonly ScreenShape _catcher;
        private readonly ScreenShape _lines;
        private readonly SizeSign _sign = new();
        private PixelPoint _pointer;
        private bool _wasActive;

        public Session(ScreenPickKind kind)
        {
            _kind = kind;
            using (RealPixels pixels = RealPixels.Use())
            {
                _screens = ScreenNative.AllScreens();
            }

            _drag = new ScreenDrag(_screens);
            _catcher = new ScreenShape(_screens, Colors.Black, alpha: 1, takesInput: true) { Input = OnInput };
            _lines = new ScreenShape(_screens, Line);
            _lines.ShowNothing();
        }

        public Task<PixelLine?> Picked => _picked.Task;

        public nint Handle => _catcher.Handle;

        public PixelRect Screens => _screens;

        public SizeSign Sign => _sign;

        public PixelLine? Marked => _drag.Line;

        public void Show()
        {
            _catcher.Show();
            _lines.Show();
        }

        public void Cancel() => _picked.TrySetResult(null);

        public void Dispose()
        {
            _sign.Close();
            _lines.Dispose();
            _catcher.Dispose();
        }

        private void End() => _picked.TrySetResult(_kind == ScreenPickKind.Measure ? _drag.End() : null);

        private bool OnInput(uint message, nint wParam, nint lParam)
        {
            switch (message)
            {
                case ScreenNative.WmMouseMove:
                    _pointer = PointOf(lParam);
                    _drag.Move(_pointer);
                    Draw();
                    return true;
                case ScreenNative.WmLeftDown:
                    _ = ScreenNative.SetCapture(_catcher.Handle);
                    _pointer = PointOf(lParam);
                    _drag.Down(_pointer);
                    Draw();
                    return true;
                case ScreenNative.WmLeftUp:
                    _pointer = PointOf(lParam);
                    _drag.Up(_pointer);
                    _ = ScreenNative.ReleaseCapture();
                    Draw();
                    if (_kind == ScreenPickKind.Area && _drag.Line is { } area)
                    {
                        _picked.TrySetResult(area);
                    }

                    return true;
                case ScreenNative.WmRightUp:
                    End();
                    return true;
                case ScreenNative.WmKeyDown:
                    return OnKey((int)wParam);
                case ScreenNative.WmActivate when (wParam & 0xFFFF) != 0:
                    _wasActive = true;
                    return false;
                case ScreenNative.WmActivate when _wasActive:
                case ScreenNative.WmDisplayChange: // the pixels are other ones now
                    End();
                    return false;
                default:
                    return false;
            }
        }

        private bool OnKey(int key)
        {
            (int x, int y) = key switch { 0x25 => (-1, 0), 0x26 => (0, -1), 0x27 => (1, 0), 0x28 => (0, 1), _ => (0, 0) };
            if ((x, y) != (0, 0))
            {
                _drag.Nudge(x, y);
                Draw();
                return true;
            }

            if (key is 0x1B or 0x0D)
            {
                End();
                return true;
            }

            return false;
        }

        private PixelPoint PointOf(nint lParam) => new(_screens.Left + (short)(lParam & 0xFFFF), _screens.Top + (short)((lParam >> 16) & 0xFFFF));

        private void Draw()
        {
            if (_picked.Task.IsCompleted)
            {
                return;
            }

            bool measures = _kind == ScreenPickKind.Measure;
            if (_drag.Line is not { } line)
            {
                _lines.ShowNothing();
                _sign.Say(_pointer, null, null, measures ? "Drag to measure · Esc ends" : "Drag over the part to record · Esc cancels");
                return;
            }

            _lines.ShowFrame(line.Box, Thickness, measures ? line : null);
            _sign.Say(_drag.IsDragging ? _pointer : line.To, RulerElementCore.SizeOf(line.Width, line.Height), measures ? RulerElementCore.DistanceOf(line.Width, line.Height) : null,
                measures && !_drag.IsDragging ? "Arrow keys: one pixel · Esc ends" : null);
        }
    }
}
