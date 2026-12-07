using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace ZapretFK.Services;

internal enum TrayMenuEntryKind
{
    Header,
    Separator,
    Action,
    Submenu
}

internal sealed class TrayMenuEntry
{
    public TrayMenuEntryKind Kind { get; init; }
    public string Label { get; init; } = string.Empty;
    public string? StatusText { get; init; }
    public bool IsRunning { get; init; }
    public bool IsEnabled { get; init; } = true;
    public bool IsChecked { get; init; }
    public bool IsToggle { get; init; }
    public Action? OnClick { get; init; }
    public List<TrayMenuEntry>? Children { get; init; }

    public static TrayMenuEntry Header(string title, bool isRunning, string statusText) => new()
    {
        Kind = TrayMenuEntryKind.Header,
        Label = title,
        IsRunning = isRunning,
        StatusText = statusText,
        IsEnabled = false
    };

    public static TrayMenuEntry Separator() => new() { Kind = TrayMenuEntryKind.Separator };

    public static TrayMenuEntry Action(
        string label,
        Action? onClick,
        bool enabled = true,
        bool isChecked = false,
        bool isToggle = false) => new()
    {
        Kind = TrayMenuEntryKind.Action,
        Label = label,
        OnClick = onClick,
        IsEnabled = enabled,
        IsChecked = isChecked,
        IsToggle = isToggle || isChecked
    };

    public static TrayMenuEntry Submenu(string label, List<TrayMenuEntry> children) => new()
    {
        Kind = TrayMenuEntryKind.Submenu,
        Label = label,
        Children = children,
        IsEnabled = children.Count > 0
    };
}

/// <summary>
/// Borderless Windows 11 tray context menu matching Electron Zapret FK (main.js / Chrome_WidgetWin_1):
/// exact compact proportions, edge-to-edge dividers and hover rows, inline green running dot,
/// zero non-client titlebar offset (ExtendsContentIntoTitleBar + SetBorderAndTitleBar), and Dark/Light sync.
/// </summary>
internal sealed class TrayPopupWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int DwmwaBorderColor = 34;

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int WsBorder = 0x00800000;
    private const int WsDlgFrame = 0x00400000;
    private const int WsThickFrame = 0x00040000;
    private const int WsCaption = 0x00C00000;
    private const uint WsPopup = 0x80000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopmost = 0x00000008;

    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const int SwHide = 0;
    private const int SwShow = 5;

    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly bool _isSubmenu;
    private readonly Border _outerBorder;
    private readonly StackPanel _itemsPanel;
    private TrayPopupWindow? _peerPopup;
    private Action<TrayMenuEntry, double>? _onSubmenuHover;
    private Action? _onAnyActionHover;
    private Action? _onDismissAll;
    private string? _activeSubmenuLabel;
    private int _deactivateEpoch;
    private bool _closed;

    public IntPtr Hwnd { get; private set; }
    public bool IsOpen { get; private set; }

    public TrayPopupWindow(bool isSubmenu = false)
    {
        _isSubmenu = isSubmenu;

        _itemsPanel = new StackPanel
        {
            Spacing = 0
        };

        _outerBorder = new Border
        {
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 6, 0, 6),
            MinWidth = isSubmenu ? 176 : 235,
            MaxWidth = 340,
            Child = _itemsPanel
        };

        _outerBorder.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                _onDismissAll?.Invoke();
            }
        };

        Content = _outerBorder;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(new Border { Width = 0, Height = 0, Visibility = Visibility.Collapsed });

        InitializeNativeChrome();

        Activated += (_, args) =>
        {
            if (_closed) return;
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                int epoch = ++_deactivateEpoch;
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(75);
                    if (_closed || !IsOpen || epoch != _deactivateEpoch)
                    {
                        return;
                    }

                    IntPtr fg = GetForegroundWindow();
                    if (fg == Hwnd || (_peerPopup != null && _peerPopup.IsOpen && fg == _peerPopup.Hwnd))
                    {
                        return;
                    }

                    _onDismissAll?.Invoke();
                });
            }
            else
            {
                _deactivateEpoch++;
            }
        };
    }

    public void ConfigureCallbacks(
        TrayPopupWindow? peerPopup,
        Action<TrayMenuEntry, double>? onSubmenuHover,
        Action? onAnyActionHover,
        Action? onDismissAll)
    {
        _peerPopup = peerPopup;
        _onSubmenuHover = onSubmenuHover;
        _onAnyActionHover = onAnyActionHover;
        _onDismissAll = onDismissAll;
    }

    public RectInt32 GetCurrentRectPx()
    {
        if (Hwnd == IntPtr.Zero || !GetWindowRect(Hwnd, out RECT r))
        {
            return new RectInt32(0, 0, 235, 213);
        }
        return new RectInt32(r.left, r.top, r.right - r.left, r.bottom - r.top);
    }

    public void ShowAtCursor(
        List<TrayMenuEntry> entries,
        int screenX,
        int screenY,
        bool isDark,
        RectInt32? parentRectPx = null)
    {
        if (_closed || Hwnd == IntPtr.Zero)
        {
            return;
        }

        _deactivateEpoch++;
        _activeSubmenuLabel = null;

        ElementTheme theme = isDark ? ElementTheme.Dark : ElementTheme.Light;
        _outerBorder.RequestedTheme = theme;
        _itemsPanel.RequestedTheme = theme;

        ApplyThemeColors(isDark);
        BuildItems(entries, isDark);

        _outerBorder.Width = double.NaN;
        _outerBorder.Height = double.NaN;
        _outerBorder.Measure(new Windows.Foundation.Size(360.0, 900.0));
        double dipWidth = Math.Clamp(Math.Ceiling(_outerBorder.DesiredSize.Width), _isSubmenu ? 176.0 : 235.0, 340.0);
        double dipHeight = Math.Clamp(Math.Ceiling(_outerBorder.DesiredSize.Height), 48.0, 680.0);

        double dpiScale = Math.Max(1.0, GetDpiForWindow(Hwnd) / 96.0);
        int pxWidth = Math.Max(160, (int)Math.Ceiling(dipWidth * dpiScale));
        int pxHeight = Math.Max(46, (int)Math.Ceiling(dipHeight * dpiScale));

        (RectInt32 workArea, RectInt32 monitorArea) = GetMonitorRectsFromPoint(screenX, screenY);
        int px;
        int py;

        if (_isSubmenu && parentRectPx.HasValue)
        {
            RectInt32 parent = parentRectPx.Value;
            int overlap = Math.Max(2, (int)Math.Round(3.0 * dpiScale));
            px = parent.X + parent.Width - overlap;
            if (px + pxWidth > monitorArea.X + monitorArea.Width - 6)
            {
                px = parent.X - pxWidth + overlap;
            }
            py = screenY - (int)Math.Round(6.0 * dpiScale);
        }
        else
        {
            px = screenX;
            if (px + pxWidth > monitorArea.X + monitorArea.Width - 6)
            {
                px = Math.Max(monitorArea.X + 6, screenX - pxWidth);
            }

            if (screenY + pxHeight <= workArea.Y + workArea.Height - 4)
            {
                py = screenY;
            }
            else
            {
                py = screenY - pxHeight;
            }
        }

        px = Math.Clamp(px, monitorArea.X + 4, Math.Max(monitorArea.X + 4, monitorArea.X + monitorArea.Width - pxWidth - 4));
        py = Math.Clamp(py, monitorArea.Y + 4, Math.Max(monitorArea.Y + 4, monitorArea.Y + monitorArea.Height - pxHeight - 4));

        _outerBorder.Width = dipWidth;
        _outerBorder.Height = dipHeight;

        IsOpen = true;
        AppWindow?.MoveAndResize(new RectInt32(px, py, pxWidth, pxHeight));
        SetWindowPos(Hwnd, HwndTopmost, px, py, pxWidth, pxHeight, SwpFrameChanged | SwpShowWindow);
        ShowWindow(Hwnd, SwShow);

        if (!_isSubmenu)
        {
            SetForegroundWindow(Hwnd);
            Activate();
        }
    }

    public void HidePopup()
    {
        if (!IsOpen && _closed)
        {
            return;
        }

        IsOpen = false;
        _activeSubmenuLabel = null;
        if (!_closed && Hwnd != IntPtr.Zero)
        {
            ShowWindow(Hwnd, SwHide);
        }
    }

    public void DestroyPopup()
    {
        if (_closed)
        {
            return;
        }

        IsOpen = false;
        _closed = true;
        try
        {
            Close();
        }
        catch
        {
        }
    }

    private void InitializeNativeChrome()
    {
        Hwnd = WindowNative.GetWindowHandle(this);
        if (Hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (AppWindow != null)
            {
                AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
                if (AppWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.IsResizable = false;
                    presenter.IsMaximizable = false;
                    presenter.IsMinimizable = false;
                    presenter.IsAlwaysOnTop = true;
                    presenter.SetBorderAndTitleBar(true, false);
                }
            }
        }
        catch
        {
        }

        int style = GetWindowLongW(Hwnd, GwlStyle);
        style &= ~(WsCaption | WsThickFrame | WsBorder | WsDlgFrame);
        style |= unchecked((int)WsPopup);
        SetWindowLongW(Hwnd, GwlStyle, style);

        int exStyle = GetWindowLongW(Hwnd, GwlExStyle);
        exStyle |= WsExToolWindow | WsExTopmost;
        SetWindowLongW(Hwnd, GwlExStyle, exStyle);

        try
        {
            if (AppWindow != null)
            {
                AppWindow.IsShownInSwitchers = false;
            }
        }
        catch
        {
        }

        int corner = DwmwcpRound;
        DwmSetWindowAttribute(Hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        SetWindowPos(Hwnd, IntPtr.Zero, -32000, -32000, 235, 213, SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        ShowWindow(Hwnd, SwHide);
    }

    private void ApplyThemeColors(bool isDark)
    {
        if (Hwnd != IntPtr.Zero)
        {
            int darkVal = isDark ? 1 : 0;
            DwmSetWindowAttribute(Hwnd, DwmwaUseImmersiveDarkMode, ref darkVal, sizeof(int));

            int corner = DwmwcpRound;
            DwmSetWindowAttribute(Hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

            // 0x00BBGGRR: Native 1px Windows 11 dark/light DWM border matching Electron Zapret
            int borderColor = isDark ? 0x00454548 : 0x00DCDCE0;
            DwmSetWindowAttribute(Hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        }

        _outerBorder.Background = new SolidColorBrush(isDark
            ? Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2D)
            : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
    }

    private void BuildItems(List<TrayMenuEntry> entries, bool isDark)
    {
        _itemsPanel.Children.Clear();

        bool hasCheckGutter = entries.Exists(e => e.Kind == TrayMenuEntryKind.Action && (e.IsToggle || e.IsChecked));

        var primaryFg = new SolidColorBrush(isDark ? Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF5) : Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1D));
        var disabledFg = new SolidColorBrush(isDark ? Color.FromArgb(0xFF, 0x7A, 0x7A, 0x80) : Color.FromArgb(0xFF, 0x9C, 0x9C, 0xA2));
        var headerFg = new SolidColorBrush(isDark ? Color.FromArgb(0xFF, 0x9B, 0x9B, 0xA2) : Color.FromArgb(0xFF, 0x6A, 0x6A, 0x70));
        var hoverBg = new SolidColorBrush(isDark ? Color.FromArgb(0xFF, 0x3E, 0x3E, 0x42) : Color.FromArgb(0xFF, 0xEA, 0xEA, 0xEE));
        var separatorBrush = new SolidColorBrush(isDark ? Color.FromArgb(0xFF, 0x3D, 0x3D, 0x41) : Color.FromArgb(0xFF, 0xE5, 0xE5, 0xE8));
        var transparentBg = new SolidColorBrush(Colors.Transparent);
        var fontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        double runningY = 6.0;

        foreach (TrayMenuEntry entry in entries)
        {
            if (entry.Kind == TrayMenuEntryKind.Separator)
            {
                _itemsPanel.Children.Add(new Rectangle
                {
                    Height = 1.0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 4, 0, 4),
                    Fill = separatorBrush
                });
                runningY += 9.0;
                continue;
            }

            if (entry.Kind == TrayMenuEntryKind.Header)
            {
                var headerRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Height = 28.0,
                    Padding = new Thickness(16, 0, 16, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };

                headerRow.Children.Add(new TextBlock
                {
                    Text = $"{entry.Label}:",
                    FontFamily = fontFamily,
                    FontSize = 12.5,
                    Foreground = headerFg,
                    VerticalAlignment = VerticalAlignment.Center
                });

                if (entry.IsRunning)
                {
                    headerRow.Children.Add(new Ellipse
                    {
                        Width = 10.5,
                        Height = 10.5,
                        Margin = new Thickness(6, 1, 6, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Fill = new SolidColorBrush(Color.FromArgb(0xFF, 0x10, 0xC9, 0x68))
                    });
                }

                if (!string.IsNullOrEmpty(entry.StatusText))
                {
                    headerRow.Children.Add(new TextBlock
                    {
                        Text = entry.StatusText,
                        FontFamily = fontFamily,
                        FontSize = 12.5,
                        Margin = entry.IsRunning ? new Thickness(0) : new Thickness(4, 0, 0, 0),
                        Foreground = headerFg,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                _itemsPanel.Children.Add(headerRow);
                runningY += 28.0;
                continue;
            }

            var rowGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = hasCheckGutter ? new GridLength(20) : new GridLength(0) },
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto }
                },
                VerticalAlignment = VerticalAlignment.Center
            };

            if (hasCheckGutter && entry.IsChecked)
            {
                var checkIcon = new FontIcon
                {
                    Glyph = "\uE73E",
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    FontSize = 10,
                    Foreground = entry.IsEnabled ? primaryFg : disabledFg,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(checkIcon, 0);
                rowGrid.Children.Add(checkIcon);
            }

            var labelText = new TextBlock
            {
                Text = entry.Label,
                FontFamily = fontFamily,
                FontSize = 13,
                Foreground = entry.IsEnabled ? primaryFg : disabledFg,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(labelText, 1);
            rowGrid.Children.Add(labelText);

            if (entry.Kind == TrayMenuEntryKind.Submenu)
            {
                var chevron = new FontIcon
                {
                    Glyph = "\uE76C",
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    FontSize = 9,
                    Margin = new Thickness(16, 1, 0, 0),
                    Foreground = entry.IsEnabled ? headerFg : disabledFg,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(chevron, 2);
                rowGrid.Children.Add(chevron);
            }

            double rowOffsetDip = runningY;
            var rowBorder = new Border
            {
                Height = 28.0,
                Margin = new Thickness(0),
                Padding = new Thickness(hasCheckGutter ? 10 : 16, 0, 16, 0),
                CornerRadius = new CornerRadius(0),
                Background = transparentBg,
                Child = rowGrid
            };

            rowBorder.PointerEntered += (_, _) =>
            {
                if (!entry.IsEnabled)
                {
                    return;
                }
                rowBorder.Background = hoverBg;
                if (entry.Kind == TrayMenuEntryKind.Submenu)
                {
                    if (!string.Equals(_activeSubmenuLabel, entry.Label, StringComparison.Ordinal))
                    {
                        _activeSubmenuLabel = entry.Label;
                        _onSubmenuHover?.Invoke(entry, rowOffsetDip);
                    }
                }
                else
                {
                    _activeSubmenuLabel = null;
                    _onAnyActionHover?.Invoke();
                }
            };

            rowBorder.PointerExited += (_, _) =>
            {
                rowBorder.Background = transparentBg;
            };

            rowBorder.PointerReleased += (_, e) =>
            {
                if (!entry.IsEnabled)
                {
                    return;
                }
                if (entry.Kind == TrayMenuEntryKind.Submenu)
                {
                    e.Handled = true;
                    _activeSubmenuLabel = entry.Label;
                    _onSubmenuHover?.Invoke(entry, rowOffsetDip);
                    return;
                }

                if (entry.OnClick != null)
                {
                    e.Handled = true;
                    Action act = entry.OnClick;
                    _onDismissAll?.Invoke();
                    DispatcherQueue.TryEnqueue(() => act());
                }
            };

            _itemsPanel.Children.Add(rowBorder);
            runningY += 28.0;
        }
    }

    private static (RectInt32 workArea, RectInt32 monitorArea) GetMonitorRectsFromPoint(int x, int y)
    {
        IntPtr hMon = MonitorFromPoint(new POINT { X = x, Y = y }, 2u /* MONITOR_DEFAULTTONEAREST */);
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (hMon != IntPtr.Zero && GetMonitorInfoW(hMon, ref mi))
        {
            return (
                new RectInt32(mi.rcWork.left, mi.rcWork.top, mi.rcWork.right - mi.rcWork.left, mi.rcWork.bottom - mi.rcWork.top),
                new RectInt32(mi.rcMonitor.left, mi.rcMonitor.top, mi.rcMonitor.right - mi.rcMonitor.left, mi.rcMonitor.bottom - mi.rcMonitor.top));
        }
        return (new RectInt32(0, 0, 1920, 1032), new RectInt32(0, 0, 1920, 1080));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
