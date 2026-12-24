using System.ComponentModel;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Services;

/// <summary>An alert raised by a Timer or Reminder card (finished countdown, due or missed reminder).</summary>
public sealed record ElementAlertNotification(
    string Title,
    string Message,
    Guid BoardId,
    Guid ItemId,
    CanvasItemType ItemType,
    bool WasMissed,
    bool PlaySound);

/// <summary>
/// The ONE notification path for element alerts (Timer and Reminder share it): an in-app toast in the Notification
/// Center and, when Maswadda is not the active window (minimized, behind other apps), a Windows notification through the
/// tray balloon. Notifications only inform: clicking one brings Maswadda forward and shows the card; nothing is snoozed,
/// completed or changed by the notification itself.
/// </summary>
public interface IElementNotificationService
{
    void Notify(ElementAlertNotification notification);
}

/// <inheritdoc cref="IElementNotificationService"/>
public sealed class ElementNotificationService : IElementNotificationService
{
    private readonly INotificationCenter _center;
    private readonly TrayBalloonNotifier _tray;
    private readonly IServiceProvider _services;
    private readonly ILogger<ElementNotificationService> _logger;

    public ElementNotificationService(
        INotificationCenter center,
        TrayBalloonNotifier tray,
        IServiceProvider services,
        ILogger<ElementNotificationService> logger)
    {
        _center = center ?? throw new ArgumentNullException(nameof(center));
        _tray = tray ?? throw new ArgumentNullException(nameof(tray));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void Notify(ElementAlertNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        _center.Publish(
            notification.Title,
            notification.Message,
            notification.WasMissed ? ToastSeverity.Warning : ToastSeverity.Info,
            NotificationCategory.Feature);

        bool balloonShown = false;
        if (!IsMainWindowActive())
        {
            balloonShown = _tray.TryShow(
                notification.Title,
                notification.Message,
                silent: !notification.PlaySound,
                onClick: () => _ = ShowCardAsync(notification.BoardId, notification.ItemId));
        }

        if (notification.PlaySound && !balloonShown)
        {
            try
            {
                SystemSounds.Asterisk.Play();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Alert sound could not be played.");
            }
        }
    }

    private static bool IsMainWindowActive()
    {
        Window? window = System.Windows.Application.Current?.MainWindow;
        return window is { IsActive: true } && window.WindowState != WindowState.Minimized;
    }

    /// <summary>The user clicked the notification: bring Maswadda forward, open the card's pad and select the card.</summary>
    private async Task ShowCardAsync(Guid boardId, Guid itemId)
    {
        try
        {
            if (System.Windows.Application.Current?.MainWindow is { } window)
            {
                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }

                window.Activate();
            }

            MainViewModel? main = _services.GetService<MainViewModel>();
            BoardViewModel? board = _services.GetService<BoardViewModel>();
            if (main is null || board is null)
            {
                return;
            }

            if (board.ActiveBoard?.Id != boardId)
            {
                await main.ShowPadAsync(boardId);
            }

            board.CenterOnItem(itemId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not show the card {ItemId} from a notification.", itemId);
        }
    }
}

/// <summary>
/// A tray icon whose balloon (Shell_NotifyIcon NIF_INFO) Windows shows as a notification even while Maswadda is
/// minimized. The icon is added on the first alert and removed when the app exits. UI thread only.
/// </summary>
public sealed class TrayBalloonNotifier : IDisposable
{
    private const int NimAdd = 0x0;
    private const int NimModify = 0x1;
    private const int NimDelete = 0x2;
    private const int NimSetVersion = 0x4;
    private const int NifMessage = 0x1;
    private const int NifIcon = 0x2;
    private const int NifTip = 0x4;
    private const int NifInfo = 0x10;
    private const int NifShowTip = 0x80;
    private const int NiifUser = 0x4;
    private const int NiifNoSound = 0x10;
    private const int NiifLargeIcon = 0x20;
    private const int NotifyIconVersion4 = 4;
    private const int WmApp = 0x8000;
    private const int CallbackMessage = WmApp + 0x2A1;
    private const int NinSelect = 0x400;
    private const int NinBalloonUserClick = 0x405;
    private const int WmLButtonUp = 0x202;
    private const int IconId = 1;
    private const string TooltipText = "Maswadda: timer and reminder alerts";

    private readonly ILogger<TrayBalloonNotifier> _logger;
    private HwndSource? _window;
    private IntPtr _icon;
    private bool _ownsIcon;
    private bool _added;
    private Action? _pendingClick;
    private bool _disposed;

    public TrayBalloonNotifier(ILogger<TrayBalloonNotifier> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Shows a Windows notification; false when it could not be shown (no shell, not on the UI thread).</summary>
    public bool TryShow(string title, string message, bool silent, Action? onClick)
    {
        if (_disposed || System.Windows.Application.Current?.Dispatcher.CheckAccess() != true)
        {
            return false;
        }

        try
        {
            if (!EnsureIcon())
            {
                return false;
            }

            NotifyIconData data = CreateData(NifInfo | NifShowTip);
            data.szInfoTitle = Truncate(title, 63);
            data.szInfo = Truncate(string.IsNullOrWhiteSpace(message) ? title : message, 255);
            data.dwInfoFlags = NiifUser | NiifLargeIcon | (silent ? NiifNoSound : 0);
            data.hBalloonIcon = _icon;
            _pendingClick = onClick;
            return Shell_NotifyIcon(NimModify, ref data);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Tray notification could not be shown.");
            return false;
        }
    }

    private bool EnsureIcon()
    {
        if (_added)
        {
            return true;
        }

        _window ??= new HwndSource(new HwndSourceParameters("MaswaddaAlerts")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE: a message-only window
        });
        _window.AddHook(WndProc);

        if (_icon == IntPtr.Zero)
        {
            _icon = LoadAppIcon(out _ownsIcon);
        }

        NotifyIconData data = CreateData(NifMessage | NifIcon | NifTip | NifShowTip);
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = TooltipText;
        if (!Shell_NotifyIcon(NimAdd, ref data))
        {
            _logger.LogWarning("Shell_NotifyIcon(NIM_ADD) failed: {Error}", new Win32Exception(Marshal.GetLastWin32Error()).Message);
            return false;
        }

        data.uTimeoutOrVersion = NotifyIconVersion4;
        Shell_NotifyIcon(NimSetVersion, ref data);
        _added = true;
        return true;
    }

    private NotifyIconData CreateData(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window?.Handle ?? IntPtr.Zero,
        uID = IconId,
        uFlags = flags,
        szTip = TooltipText,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != CallbackMessage)
        {
            return IntPtr.Zero;
        }

        int eventCode = (int)((long)lParam & 0xFFFF);
        if (eventCode is NinBalloonUserClick or NinSelect or WmLButtonUp)
        {
            handled = true;
            Action click = _pendingClick ?? BringMainWindowForward;
            _pendingClick = null;
            try
            {
                click();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Tray notification click failed.");
            }
        }

        return IntPtr.Zero;
    }

    private static void BringMainWindowForward()
    {
        if (System.Windows.Application.Current?.MainWindow is { } window)
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            window.Activate();
        }
    }

    private static IntPtr LoadAppIcon(out bool owned)
    {
        owned = false;
        string? exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            IntPtr[] small = new IntPtr[1];
            IntPtr[] large = new IntPtr[1];
            if (ExtractIconEx(exe, 0, large, small, 1) > 0)
            {
                if (small[0] != IntPtr.Zero)
                {
                    DestroyIconIfSet(large[0]);
                    owned = true;
                    return small[0];
                }

                if (large[0] != IntPtr.Zero)
                {
                    owned = true;
                    return large[0];
                }
            }
        }

        return LoadIcon(IntPtr.Zero, new IntPtr(32516)); // IDI_INFORMATION (shared, not destroyed)
    }

    private static void DestroyIconIfSet(IntPtr icon)
    {
        if (icon != IntPtr.Zero)
        {
            DestroyIcon(icon);
        }
    }

    private static string Truncate(string? text, int max)
    {
        string value = text ?? string.Empty;
        return value.Length <= max ? value : value[..(max - 1)] + "…";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (_added)
            {
                NotifyIconData data = CreateData(0);
                Shell_NotifyIcon(NimDelete, ref data);
                _added = false;
            }

            if (_ownsIcon)
            {
                DestroyIconIfSet(_icon);
            }

            _icon = IntPtr.Zero;
            _window?.RemoveHook(WndProc);
            _window?.Dispose();
            _window = null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignored error while removing the tray icon.");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public int dwState;
        public int dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public int uTimeoutOrVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(int dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);
}
