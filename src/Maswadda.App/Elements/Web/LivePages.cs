using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Maswadda.App.Elements;

/// <summary>
/// Decides which cards have their page loaded. Measured with four pages of learn.microsoft.com and Wikipedia (Windows 11 laptop, RTX 5050):
/// the first costs about 240 MB in the browser's processes and each further one 90 to 160 MB, with 50 to 80 MB each in the app;
/// four together about 600 MB. So only cards on screen that are large enough to read have one, and never more than
/// <see cref="Most"/>; the others show their last picture. It looks a few times a
/// second and starts a page only when its card stands still, so moving and zooming the pad never waits for a browser.
/// The window pauses about 100 ms when one of these few browsers is made, as its control sets up Direct3D on this thread.
/// </summary>
public static class LivePages
{
    /// <summary>The most pages loaded at once.</summary>
    public const int Most = 4;

    /// <summary>A page that is not seen any more stays this long, for a pad that is moved back.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(300);

    [ThreadStatic]
    private static List<CardWebView>? _cards;

    [ThreadStatic]
    private static DispatcherTimer? _timer;

    public static int LiveCount => _cards?.Count(c => c.IsLive) ?? 0;

    public static void Add(CardWebView card)
    {
        _cards ??= [];
        if (_cards.Contains(card))
        {
            return;
        }

        _cards.Add(card);
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
            _timer.Tick += (_, _) => Look();
        }

        _timer.Start();
    }

    public static void Remove(CardWebView card)
    {
        _cards?.Remove(card);
        if (_cards is null or { Count: 0 })
        {
            _timer?.Stop();
        }
    }

    private static void Look()
    {
        long now = Stopwatch.GetTimestamp();
        List<CardWebView> wanted = [];
        foreach (CardWebView card in _cards!)
        {
            if (card.LookAtPlace(now))
            {
                wanted.Add(card);
            }
            else if (card.IsLive && Stopwatch.GetElapsedTime(card.LastSeen, now) > Grace)
            {
                _ = card.StopAsync();
            }
        }

        // Each card gets a turn to take its first picture.
        if (!_cards.Any(c => c.IsStarting) && wanted.Skip(Most).Any() && wanted.FirstOrDefault(c => c is { IsLive: false, HasPicture: false, HadTurn: false, IsStill: true }) is { } first)
        {
            first.LastUsed = now;
        }

        List<CardWebView> order = [.. wanted.OrderByDescending(c => c.IsWaiting).ThenByDescending(c => c.LastUsed)];
        foreach (CardWebView card in order.Skip(Most).Where(c => c.IsLive))
        {
            _ = card.StopAsync();
        }

        // Pages in their grace make room too, and one page starts at a time.
        if (!_cards.Any(c => c.IsStarting) && order.Take(Most).FirstOrDefault(c => !c.IsLive && c.IsStill) is { } next)
        {
            if (LiveCount < Most)
            {
                next.LastUsed = Math.Max(next.LastUsed, now);
                _ = next.StartAsync();
            }
            else if (_cards.Where(c => c.IsLive && !wanted.Contains(c)).MinBy(c => c.LastSeen) is { } unseen)
            {
                _ = unseen.StopAsync();
            }
        }
    }
}
