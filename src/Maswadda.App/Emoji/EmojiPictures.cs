using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Maswadda.App.Emoji;

/// <summary>
/// The drawn emoji, kept by emoji and size. A new one is drawn by a background task, a few milliseconds each; until then its
/// place shows the emoji in one colour, as WPF draws it. It stays so when Windows cannot draw it in colour.
/// </summary>
public static class EmojiPictures
{
    private const int MostKept = 512;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<(string Emoji, int Size), BitmapSource?> Drawn = [];
    private static readonly Queue<(string Emoji, int Size)> Oldest = new();
    private static readonly Dictionary<(string Emoji, int Size), List<UIElement>> Waiting = [];
    private static Task _drawing = Task.CompletedTask;
    private static ColourFont? _font;
    private static bool _cannotDraw;

    /// <summary>How many are kept now, for tests.</summary>
    public static int Kept
    {
        get
        {
            lock (Gate)
            {
                return Drawn.Count;
            }
        }
    }

    /// <summary>Drawn at up to four times the text's size, so it is sharp up to the pad's largest zoom. Close sizes share one.</summary>
    public static int SizeFor(double fontSize, double pixelsPerDip) =>
        (fontSize * pixelsPerDip * 4) switch { <= 32 => 32, <= 64 => 64, <= 128 => 128, _ => 256 };

    /// <summary>The picture, or null while it is being drawn (<paramref name="asker"/> then draws itself again) or cannot be.</summary>
    public static BitmapSource? Get(string emoji, int size, UIElement asker)
    {
        lock (Gate)
        {
            if (_cannotDraw)
            {
                return null;
            }

            if (Drawn.TryGetValue((emoji, size), out BitmapSource? picture))
            {
                return picture;
            }

            if (!Waiting.TryGetValue((emoji, size), out List<UIElement>? askers))
            {
                Waiting.Add((emoji, size), askers = []);
            }

            askers.Add(asker);
            if (_drawing.IsCompleted)
            {
                _drawing = Task.Run(DrawWaiting);
            }

            return null;
        }
    }

    /// <summary>Waits until every asked emoji is drawn and will be shown by the next layout. For the pad's PNG export; UI thread only.</summary>
    public static void Finish()
    {
        Task drawing;
        lock (Gate)
        {
            drawing = _drawing;
        }

        if (!drawing.IsCompleted)
        {
            drawing.Wait();
        }

        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Render); // after the higher priority below
    }

    /// <summary>Forgets every picture; with <paramref name="cannotDraw"/> as on a Windows without colour fonts. For tests.</summary>
    public static void Reset(bool cannotDraw = false)
    {
        lock (Gate)
        {
            Drawn.Clear();
            Oldest.Clear();
            _cannotDraw = cannotDraw;
        }
    }

    private static void DrawWaiting()
    {
        while (true)
        {
            (string Emoji, int Size) next;
            lock (Gate)
            {
                if (Waiting.Count == 0)
                {
                    _drawing = Task.CompletedTask;
                    return;
                }

                next = Waiting.Keys.First();
            }

            BitmapSource? picture = Draw(next.Emoji, next.Size);
            List<UIElement> askers;
            lock (Gate)
            {
                if (Drawn.TryAdd(next, picture))
                {
                    Oldest.Enqueue(next);
                }

                if (Oldest.Count > MostKept)
                {
                    Drawn.Remove(Oldest.Dequeue());
                }

                askers = Waiting[next];
                Waiting.Remove(next);
            }

            if (picture is null)
            {
                continue;
            }

            foreach (IGrouping<Dispatcher, UIElement> screen in askers.Distinct().GroupBy(a => a.Dispatcher))
            {
                UIElement[] ready = [.. screen];
                screen.Key.BeginInvoke(DispatcherPriority.DataBind, () => Array.ForEach(ready, r => r.InvalidateVisual()));
            }
        }
    }

    private static BitmapSource? Draw(string emoji, int size)
    {
        try
        {
            _font ??= new ColourFont();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"No colour emoji on this Windows: {ex}");
            lock (Gate)
            {
                _cannotDraw = true;
            }

            return null;
        }

        try
        {
            return _font.Draw(emoji, size);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"An emoji could not be drawn in colour: {ex}");
            return null;
        }
    }
}
