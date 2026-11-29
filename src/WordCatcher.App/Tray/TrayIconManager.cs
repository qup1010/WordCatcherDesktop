using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using WordCatcher.App.Services;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Tray;

public sealed class TrayIconManager : IDisposable
{
    private static readonly FieldInfo? NotifyIconAddedField =
        typeof(NotifyIcon).GetField("_added", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _applicationIcon;
    private readonly HotkeyManager _hotkeyManager;
    private readonly ISettingsService? _settingsService;
    private readonly ILogger<TrayIconManager>? _logger;
    private Action? _notificationAction;
    private TrayContextMenuWindow? _activeMenuWindow;
    private DispatcherTimer? _retryTimer;
    private int _retryCount;
    private bool _disposed;

    public event Action? ToggleLibraryRequested;
    public event Action? OpenLibraryRequested;
    public event Action? OpenLookupRequested;
    public event Action? OpenSettingsRequested;
#pragma warning disable CS0067 // Retained for backwards compatibility with existing subscribers
    public event Action? CaptureNowRequested;
#pragma warning restore CS0067
    public event Action? OcrCaptureRequested;
    public event Action<bool>? MouseSelectionToggled;

    public TrayIconManager(
        HotkeyManager hotkeyManager,
        ISettingsService? settingsService = null,
        ILogger<TrayIconManager>? logger = null)
    {
        _hotkeyManager = hotkeyManager;
        _settingsService = settingsService;
        _logger = logger;
        _applicationIcon = LoadApplicationIcon(_logger);

        _notifyIcon = new NotifyIcon
        {
            Text = BuildTooltipText(_hotkeyManager.IsEnabled),
            Icon = _applicationIcon,
            Visible = true
        };

        _notifyIcon.MouseClick += OnNotifyIconMouseClick;
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            var action = _notificationAction;
            _notificationAction = null;
            action?.Invoke();
        };

        if (IsIconAddedToShell())
        {
            _logger?.LogInformation("System tray icon registered (Size={Width}x{Height})",
                _applicationIcon.Width, _applicationIcon.Height);
        }
        else
        {
            _logger?.LogWarning("Initial Shell_NotifyIcon registration did not confirm; scheduling retry");
            ScheduleRegistrationRetry();
        }
    }

    internal static string BuildTooltipText(bool hotkeysEnabled) =>
        hotkeysEnabled ? "Word Catcher" : "Word Catcher（快捷键已暂停）";

    public void RefreshTooltip()
    {
        if (_disposed) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            _ = dispatcher.InvokeAsync(RefreshTooltip);
            return;
        }
        if (_disposed) return;
        _notifyIcon.Text = BuildTooltipText(_hotkeyManager.IsEnabled);
    }

    private void OnNotifyIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            (ToggleLibraryRequested ?? OpenLibraryRequested)?.Invoke();
        }
        else if (e.Button == MouseButtons.Middle)
        {
            OcrCaptureRequested?.Invoke();
        }
        else if (e.Button == MouseButtons.Right)
        {
            ShowContextMenu();
        }
    }

    private void ShowContextMenu()
    {
        if (_disposed) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            _ = dispatcher.InvokeAsync(ShowContextMenu);
            return;
        }

        _activeMenuWindow?.SafeClose();

        var settings = _settingsService?.Current;
        var mouseEnabled = settings?.MouseSelection.Enabled ?? true;
        var hotkeyText = settings?.HotkeyEnabled != false
            ? (!string.IsNullOrWhiteSpace(settings?.Hotkey) ? settings.Hotkey : AppSettings.DefaultHotkey)
            : "已关闭";
        var ocrHotkeyText = settings?.OcrHotkeyEnabled != false
            ? (!string.IsNullOrWhiteSpace(settings?.OcrHotkey) ? settings.OcrHotkey : AppSettings.DefaultOcrHotkey)
            : "已关闭";

        var snapshot = new TrayMenuSnapshot(
            mouseEnabled,
            _hotkeyManager.IsEnabled,
            hotkeyText,
            ocrHotkeyText);

        var actions = new TrayMenuActions(
            OpenLibrary: () => OpenLibraryRequested?.Invoke(),
            OpenLookup: () => OpenLookupRequested?.Invoke(),
            TriggerOcrCapture: () => OcrCaptureRequested?.Invoke(),
            ToggleMouseSelection: () =>
            {
                var current = _settingsService?.Current.MouseSelection.Enabled ?? true;
                MouseSelectionToggled?.Invoke(!current);
            },
            ToggleHotkeys: () =>
            {
                _hotkeyManager.SetEnabled(!_hotkeyManager.IsEnabled);
                RefreshTooltip();
            },
            OpenSettings: () => OpenSettingsRequested?.Invoke(),
            ExitApp: () =>
            {
                _notifyIcon.Visible = false;
                System.Windows.Application.Current?.Shutdown();
            });

        var menuWindow = new TrayContextMenuWindow(snapshot, actions);
        _activeMenuWindow = menuWindow;
        menuWindow.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeMenuWindow, menuWindow))
                _activeMenuWindow = null;
        };
        menuWindow.ShowAtCursor();
    }

    public void EnsureVisible()
    {
        if (_disposed) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            _ = dispatcher.InvokeAsync(EnsureVisible);
            return;
        }
        if (_disposed) return;

        if (IsIconAddedToShell())
            return;

        _logger?.LogWarning("Tray icon not yet registered in shell; re-applying Visible=true");
        _notifyIcon.Visible = false;
        _notifyIcon.Visible = true;
        if (!IsIconAddedToShell())
        {
            ScheduleRegistrationRetry();
        }
        else
        {
            _logger?.LogInformation("System tray icon registered after retry");
        }
    }

    internal bool IsIconAddedToShell()
    {
        if (NotifyIconAddedField?.GetValue(_notifyIcon) is bool added)
            return added;
        return _notifyIcon.Visible;
    }

    private void ScheduleRegistrationRetry()
    {
        if (_disposed || _retryTimer != null) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) return;

        _retryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _retryTimer.Tick += (_, _) =>
        {
            if (_disposed || _retryCount >= 6 || IsIconAddedToShell())
            {
                _retryTimer?.Stop();
                _retryTimer = null;
                return;
            }

            _retryCount++;
            _notifyIcon.Visible = false;
            _notifyIcon.Visible = true;
            if (IsIconAddedToShell())
            {
                _logger?.LogInformation("System tray icon registered on retry attempt {Attempt}", _retryCount);
                _retryTimer?.Stop();
                _retryTimer = null;
            }
            else if (_retryCount >= 6)
            {
                _logger?.LogWarning("System tray icon could not be confirmed after {Attempts} attempts", _retryCount);
                _retryTimer?.Stop();
                _retryTimer = null;
            }
        };
        _retryTimer.Start();
    }

    public void ShowNotification(string title, string message, ToolTipIcon icon = ToolTipIcon.Info, Action? onClick = null)
    {
        _notificationAction = onClick;
        _notifyIcon.ShowBalloonTip(3000, title, message, icon);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _retryTimer?.Stop();
        _retryTimer = null;
        _activeMenuWindow?.SafeClose();
        _activeMenuWindow = null;
        _notifyIcon.MouseClick -= OnNotifyIconMouseClick;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _applicationIcon.Dispose();
    }

    private static Icon LoadApplicationIcon(ILogger? logger)
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri(
                "pack://application:,,,/WordCatcher.App;component/Assets/WordCatcher.ico"));
            if (resource != null)
            {
                using var stream = resource.Stream;
                using var icon = new Icon(stream, SystemInformation.SmallIconSize);
                // 克隆后释放资源流，托盘直接使用对应 DPI 的小尺寸帧。
                var cloned = (Icon)icon.Clone();
                if (cloned.Handle != IntPtr.Zero)
                    return cloned;
                cloned.Dispose();
            }
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to load tray icon from pack resource; falling back to executable icon");
        }

        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            try
            {
                var icon = Icon.ExtractAssociatedIcon(processPath);
                if (icon != null && icon.Handle != IntPtr.Zero)
                {
                    return icon;
                }
                icon?.Dispose();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to extract tray icon from executable; falling back to system icon");
            }
        }

        return (Icon)SystemIcons.Application.Clone();
    }
}
