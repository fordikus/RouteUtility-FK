using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

/// <summary>
/// Native Win32 system tray icon (Shell_NotifyIconW) pairing with a native Windows 11
/// Win32 HMENU (CreatePopupMenu / TrackPopupMenuEx) matching Electron Zapret FK (main.js)
/// with live Dark/Light theme switching via uxtheme SetPreferredAppMode &amp; FlushMenuThemes.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint WmNull = 0x0000;
    private const uint WmApp = 0x8000;
    private const uint WmTrayIcon = WmApp + 1;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetVersion = 0x00000004;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint MfString = 0x00000000;
    private const uint MfGrayed = 0x00000001;
    private const uint MfDisabled = 0x00000002;
    private const uint MfPopup = 0x00000010;
    private const uint MfSeparator = 0x00000800;

    private const uint MiimState = 0x00000001;
    private const uint MiimId = 0x00000002;
    private const uint MiimSubMenu = 0x00000004;
    private const uint MiimString = 0x00000040;
    private const uint MiimFType = 0x00000100;
    private const uint MftString = 0x00000000;
    private const uint MftRadioCheck = 0x00000200;
    private const uint MfsChecked = 0x00000008;
    private const uint MfsDisabled = 0x00000003;

    private const uint TpmLeftAlign = 0x0000;
    private const uint TpmBottomAlign = 0x0020;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCmd = 0x0100;

    private const int DwmwaUseImmersiveDarkMode = 20;

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultColor = 0x00000000;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private readonly MainViewModel _vm;
    private readonly Action _showOrToggleWindow;
    private readonly Action _showWindow;
    private readonly Action<string> _navigateSection;
    private readonly Action _exitApplication;
    private readonly WndProcDelegate _wndProc;

    private IntPtr _hwnd;
    private IntPtr _activeIcon;
    private IntPtr _inactiveIcon;
    private bool _menuOpen;
    private long _lastMenuOpenMs;
    private bool _iconAdded;
    private bool _disposed;
    private bool _lastRunningState;
    private string _lastTooltip = string.Empty;

    public TrayIconService(
        MainViewModel vm,
        Action showOrToggleWindow,
        Action showWindow,
        Action<string> navigateSection,
        Action exitApplication)
    {
        _vm = vm;
        _showOrToggleWindow = showOrToggleWindow;
        _showWindow = showWindow;
        _navigateSection = navigateSection;
        _exitApplication = exitApplication;
        _wndProc = WindowProc;

        CreateHiddenWindow();
        _ = LoadStatusIconsAsync();
    }

    public void UpdateStatus(bool isRunning, bool vpnActive)
    {
        if (_disposed || _hwnd == IntPtr.Zero)
        {
            return;
        }

        bool en = _vm.IsEnglish;
        string stateLabel = isRunning ? (en ? "Running" : "Запущен") : (en ? "Stopped" : "Остановлен");
        string vpnSuffix = vpnActive ? (en ? " (VPN active)" : " (VPN активен)") : string.Empty;
        string tip = $"Zapret FK — {stateLabel}{vpnSuffix}";
        if (tip.Length > 127) tip = tip[..127];

        bool stateChanged = isRunning != _lastRunningState;
        bool tipChanged = !string.Equals(tip, _lastTooltip, StringComparison.Ordinal);
        if (_iconAdded && !stateChanged && !tipChanged)
        {
            return;
        }

        _lastRunningState = isRunning;
        _lastTooltip = tip;

        IntPtr hIcon = isRunning ? _activeIcon : _inactiveIcon;
        if (hIcon == IntPtr.Zero)
        {
            hIcon = _activeIcon != IntPtr.Zero ? _activeIcon : _inactiveIcon;
        }

        var nid = CreateBaseNotifyIconData();
        nid.uFlags = NifMessage | NifTip | (hIcon != IntPtr.Zero ? NifIcon : 0u);
        nid.hIcon = hIcon;
        nid.szTip = tip;

        if (!_iconAdded)
        {
            if (Shell_NotifyIconW(NimAdd, ref nid))
            {
                _iconAdded = true;
                nid.uTimeoutOrVersion = 4;
                Shell_NotifyIconW(NimSetVersion, ref nid);
            }
        }
        else
        {
            Shell_NotifyIconW(NimModify, ref nid);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_menuOpen)
        {
            EndMenu();
        }

        if (_iconAdded && _hwnd != IntPtr.Zero)
        {
            var nid = CreateBaseNotifyIconData();
            Shell_NotifyIconW(NimDelete, ref nid);
            _iconAdded = false;
        }

        if (_activeIcon != IntPtr.Zero)
        {
            DestroyIcon(_activeIcon);
            _activeIcon = IntPtr.Zero;
        }

        if (_inactiveIcon != IntPtr.Zero)
        {
            DestroyIcon(_inactiveIcon);
            _inactiveIcon = IntPtr.Zero;
        }

        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    private void CreateHiddenWindow()
    {
        string clsName = $"ZapretFKTrayWnd_{Environment.ProcessId}";
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = _wndProc,
            lpszClassName = clsName
        };

        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(0, clsName, "ZapretFKTrayHost", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    private async Task LoadStatusIconsAsync()
    {
        string activePng = Path.Combine(AppContext.BaseDirectory, "Assets", "tray-active.png");
        string inactivePng = Path.Combine(AppContext.BaseDirectory, "Assets", "tray-inactive.png");
        string fallbackIco = Path.Combine(AppContext.BaseDirectory, "Assets", "app-icon.ico");

        IntPtr activeH = await CreateHIconFromPngAsync(activePng).ConfigureAwait(false);
        IntPtr inactiveH = await CreateHIconFromPngAsync(inactivePng).ConfigureAwait(false);

        if (activeH == IntPtr.Zero && File.Exists(fallbackIco))
        {
            activeH = LoadImageW(IntPtr.Zero, fallbackIco, ImageIcon, 32, 32, LrLoadFromFile | LrDefaultColor);
        }
        if (inactiveH == IntPtr.Zero && File.Exists(fallbackIco))
        {
            inactiveH = LoadImageW(IntPtr.Zero, fallbackIco, ImageIcon, 32, 32, LrLoadFromFile | LrDefaultColor);
        }

        if (_disposed)
        {
            if (activeH != IntPtr.Zero) DestroyIcon(activeH);
            if (inactiveH != IntPtr.Zero) DestroyIcon(inactiveH);
            return;
        }

        _activeIcon = activeH;
        _inactiveIcon = inactiveH;

        App.MainWindow?.DispatcherQueue?.TryEnqueue(() => UpdateStatus(_vm.IsZapretRunning, _vm.IsVpnAlertVisible));
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTrayIcon)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WmLButtonUp || mouseMsg == WmLButtonDblClk)
            {
                _showOrToggleWindow();
                return IntPtr.Zero;
            }
            if (mouseMsg == WmRButtonUp || mouseMsg == WmContextMenu)
            {
                long nowMs = Environment.TickCount64;
                if (nowMs - _lastMenuOpenMs >= 160)
                {
                    _lastMenuOpenMs = nowMs;
                    ShowContextMenu();
                }
                return IntPtr.Zero;
            }
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private bool ResolveIsDarkTheme()
    {
        if (_vm.ThemeIndex == 1)
        {
            return true;
        }
        if (_vm.ThemeIndex == 2)
        {
            return false;
        }

        if (App.MainWindow is { Visible: true, Content: FrameworkElement root })
        {
            return root.ActualTheme == ElementTheme.Dark;
        }
        return SystemThemeHelper.IsWindowsAppsDarkTheme();
    }

    private void ApplyNativeMenuTheme(bool isDark)
    {
        try
        {
            SystemThemeHelper.SetPreferredMenuTheme(isDark, _hwnd);
            if (_hwnd != IntPtr.Zero)
            {
                int darkVal = isDark ? 1 : 0;
                DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref darkVal, sizeof(int));
            }
        }
        catch
        {
        }
    }

    private void ShowContextMenu()
    {
        if (_disposed || _hwnd == IntPtr.Zero || _menuOpen)
        {
            return;
        }

        bool isDark = ResolveIsDarkTheme();
        ApplyNativeMenuTheme(isDark);

        bool en = _vm.IsEnglish;
        bool running = _vm.IsZapretRunning;
        bool canControl = _vm.IsZapretControlEnabled;
        bool vpnActive = _vm.IsVpnAlertVisible;
        string statusText = _vm.IsForeignZapretBannerVisible
            ? (en ? "External" : "Сторонний")
            : (running
                ? (vpnActive ? (en ? "Running · VPN" : "Работает · VPN") : (en ? "Running" : "Работает"))
                : (vpnActive ? (en ? "Stopped · VPN" : "Остановлен · VPN") : (en ? "Stopped" : "Остановлен")));

        var entries = new List<TrayMenuEntry>
        {
            TrayMenuEntry.Header($"Zapret: {statusText}"),
            TrayMenuEntry.Separator(),
            TrayMenuEntry.Action(en ? "Open window" : "Открыть окно", _showWindow),
            TrayMenuEntry.Action(en ? "Start" : "Запустить", () => _vm.ToggleZapretCommand.Execute(null), enabled: canControl && !running),
            TrayMenuEntry.Action(en ? "Restart" : "Перезапустить", () => _vm.RestartZapretCommand.Execute(null), enabled: canControl),
            TrayMenuEntry.Action(en ? "Stop" : "Остановить", () => _vm.ToggleZapretCommand.Execute(null), enabled: canControl && running)
        };

        var submenus = new List<TrayMenuEntry>();

        if (_vm.TraySubmenuStrategies && _vm.StrategyPresets.Count > 0)
        {
            var stratItems = new List<TrayMenuEntry>();
            foreach (string strat in _vm.StrategyPresets)
            {
                string captured = strat;
                stratItems.Add(TrayMenuEntry.Action(
                    captured,
                    () => _vm.CurrentStrategy = captured,
                    isChecked: string.Equals(captured, _vm.CurrentStrategy, StringComparison.Ordinal),
                    isToggle: false));
            }
            submenus.Add(TrayMenuEntry.Submenu(en ? "Strategies" : "Стратегии", stratItems));
        }

        if (_vm.TraySubmenuGameFilter)
        {
            (int Idx, string Label)[] gfItems =
            [
                (0, en ? "Off" : "Отключен"),
                (1, en ? "TCP & UDP" : "TCP и UDP"),
                (2, en ? "TCP only" : "Только TCP"),
                (3, en ? "UDP only" : "Только UDP")
            ];
            var items = new List<TrayMenuEntry>();
            foreach (var item in gfItems)
            {
                int idx = item.Idx;
                items.Add(TrayMenuEntry.Action(item.Label, () => _vm.GameFilterIndex = idx, isChecked: _vm.GameFilterIndex == idx, isToggle: false));
            }
            submenus.Add(TrayMenuEntry.Submenu("Game Filter", items));
        }

        if (_vm.TraySubmenuIpsetFilter)
        {
            (int Idx, string Label)[] ipItems =
            [
                (0, en ? "Off" : "Отключен"),
                (1, en ? "Loaded" : "Загруженный"),
                (2, en ? "All IPs" : "Все IP-адреса")
            ];
            var items = new List<TrayMenuEntry>();
            foreach (var item in ipItems)
            {
                int idx = item.Idx;
                items.Add(TrayMenuEntry.Action(item.Label, () => _vm.IpSetFilterIndex = idx, isChecked: _vm.IpSetFilterIndex == idx, isToggle: false));
            }
            submenus.Add(TrayMenuEntry.Submenu(en ? "IPSet filter" : "IPSet фильтр", items));
        }

        if (_vm.TraySubmenuOpen)
        {
            (string Tag, string Label)[] sections =
            [
                ("Главная", _vm.NavHomeLabel),
                ("Диагностика", _vm.NavDiagnosticsLabel),
                ("Телеграм прокси", _vm.NavTgProxyLabel),
                ("DNS", _vm.NavDnsLabel),
                ("Hosts", _vm.NavHostsLabel),
                ("Обновления", _vm.NavUpdatesLabel),
                ("Настройки", _vm.NavSettingsLabel),
                ("О приложении", _vm.NavAboutLabel)
            ];
            var items = new List<TrayMenuEntry>();
            foreach (var sec in sections)
            {
                string capturedTag = sec.Tag;
                items.Add(TrayMenuEntry.Action(sec.Label, () =>
                {
                    _showWindow();
                    _navigateSection(capturedTag);
                }));
            }
            submenus.Add(TrayMenuEntry.Submenu(en ? "Open section" : "Открыть раздел", items));
        }

        if (_vm.TrayTools)
        {
            submenus.Add(TrayMenuEntry.Submenu(en ? "Tools" : "Инструменты", new List<TrayMenuEntry>
            {
                TrayMenuEntry.Action(en ? "bin folder" : "Папка bin", () => OpenFolder(AppPaths.BinDir)),
                TrayMenuEntry.Action(en ? "lists folder" : "Папка lists", () => OpenFolder(AppPaths.ListsDir)),
                TrayMenuEntry.Action(en ? "Copy activity log" : "Скопировать журнал работы", () => _vm.CopyLogsCommand.Execute(null))
            }));
        }

        if (_vm.TrayQuickSettings)
        {
            submenus.Add(TrayMenuEntry.Submenu(en ? "Quick options" : "Быстрые настройки", new List<TrayMenuEntry>
            {
                TrayMenuEntry.Action(en ? "winws autostart" : "Автозапуск winws", () => _vm.AutostartWinws = !_vm.AutostartWinws, isChecked: _vm.AutostartWinws, isToggle: true),
                TrayMenuEntry.Action(en ? "App autostart" : "Автозапуск программы", () => _vm.AutostartApp = !_vm.AutostartApp, isChecked: _vm.AutostartApp, isToggle: true),
                TrayMenuEntry.Action(en ? "Proxy autostart" : "Автозапуск прокси", () => _vm.AutostartProxy = !_vm.AutostartProxy, isChecked: _vm.AutostartProxy, isToggle: true),
                TrayMenuEntry.Action(en ? "Start minimized" : "Запуск свёрнутым в трей", () => _vm.StartMinimized = !_vm.StartMinimized, isChecked: _vm.StartMinimized, isToggle: true)
            }));
        }

        if (submenus.Count > 0)
        {
            entries.Add(TrayMenuEntry.Separator());
            entries.AddRange(submenus);
        }

        entries.Add(TrayMenuEntry.Separator());
        entries.Add(TrayMenuEntry.Action(en ? "Exit" : "Выход", _exitApplication));

        IntPtr rootMenu = CreatePopupMenu();
        if (rootMenu == IntPtr.Zero)
        {
            return;
        }

        var actions = new Dictionary<uint, Action>();
        uint nextId = 100;
        PopulateNativeMenu(rootMenu, entries, actions, ref nextId);

        GetCursorPos(out POINT pt);
        SetForegroundWindow(_hwnd);

        _menuOpen = true;
        uint selectedCmd;
        try
        {
            selectedCmd = TrackPopupMenuEx(
                rootMenu,
                TpmLeftAlign | TpmBottomAlign | TpmRightButton | TpmReturnCmd,
                pt.X,
                pt.Y,
                _hwnd,
                IntPtr.Zero);
        }
        finally
        {
            _menuOpen = false;
            PostMessageW(_hwnd, WmNull, IntPtr.Zero, IntPtr.Zero);
            DestroyMenu(rootMenu);
        }

        if (selectedCmd != 0 && actions.TryGetValue(selectedCmd, out Action? action))
        {
            action();
        }
    }

    private static void PopulateNativeMenu(
        IntPtr hMenu,
        List<TrayMenuEntry> entries,
        Dictionary<uint, Action> actions,
        ref uint nextId)
    {
        uint pos = 0;
        foreach (TrayMenuEntry entry in entries)
        {
            if (entry.Kind == TrayMenuEntryKind.Separator)
            {
                AppendMenuW(hMenu, MfSeparator, UIntPtr.Zero, null);
                pos++;
                continue;
            }

            if (entry.Kind == TrayMenuEntryKind.Header)
            {
                AppendMenuW(hMenu, MfString | MfDisabled | MfGrayed, UIntPtr.Zero, entry.Label);
                pos++;
                continue;
            }

            if (entry.Kind == TrayMenuEntryKind.Submenu && entry.Children != null && entry.Children.Count > 0)
            {
                IntPtr subMenu = CreatePopupMenu();
                if (subMenu == IntPtr.Zero)
                {
                    continue;
                }

                PopulateNativeMenu(subMenu, entry.Children, actions, ref nextId);

                var subInfo = new MENUITEMINFOW
                {
                    cbSize = (uint)Marshal.SizeOf<MENUITEMINFOW>(),
                    fMask = MiimFType | MiimString | MiimSubMenu,
                    fType = MftString,
                    hSubMenu = subMenu,
                    dwTypeData = entry.Label,
                    cch = (uint)entry.Label.Length
                };
                InsertMenuItemW(hMenu, pos++, true, ref subInfo);
                continue;
            }

            uint id = nextId++;
            if (entry.OnClick != null)
            {
                actions[id] = entry.OnClick;
            }

            bool isRadio = !entry.IsToggle && entry.IsChecked;
            uint fType = MftString | (isRadio ? MftRadioCheck : 0u);
            uint fState = (entry.IsChecked ? MfsChecked : 0u) | (entry.IsEnabled ? 0u : MfsDisabled);

            var itemInfo = new MENUITEMINFOW
            {
                cbSize = (uint)Marshal.SizeOf<MENUITEMINFOW>(),
                fMask = MiimId | MiimFType | MiimString | MiimState,
                fType = fType,
                fState = fState,
                wID = id,
                dwTypeData = entry.Label,
                cch = (uint)entry.Label.Length
            };
            InsertMenuItemW(hMenu, pos++, true, ref itemInfo);
        }
    }

    private enum TrayMenuEntryKind
    {
        Header,
        Separator,
        Action,
        Submenu
    }

    private sealed class TrayMenuEntry
    {
        public TrayMenuEntryKind Kind { get; init; }
        public string Label { get; init; } = string.Empty;
        public bool IsEnabled { get; init; } = true;
        public bool IsChecked { get; init; }
        public bool IsToggle { get; init; }
        public Action? OnClick { get; init; }
        public List<TrayMenuEntry>? Children { get; init; }

        public static TrayMenuEntry Header(string label) => new()
        {
            Kind = TrayMenuEntryKind.Header,
            Label = label,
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
            IsToggle = isToggle
        };

        public static TrayMenuEntry Submenu(string label, List<TrayMenuEntry> children) => new()
        {
            Kind = TrayMenuEntryKind.Submenu,
            Label = label,
            Children = children
        };
    }

    private NOTIFYICONDATAW CreateBaseNotifyIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uCallbackMessage = WmTrayIcon
    };

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private static async Task<IntPtr> CreateHIconFromPngAsync(string pngPath)
    {
        try
        {
            if (!File.Exists(pngPath)) return IntPtr.Zero;

            StorageFile file = await StorageFile.GetFileFromPathAsync(pngPath);
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            PixelDataProvider pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                new BitmapTransform { ScaledWidth = 32, ScaledHeight = 32, InterpolationMode = BitmapInterpolationMode.Fant },
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);

            byte[] pixels = pixelData.DetachPixelData();
            IntPtr hColor = CreateBitmap(32, 32, 1, 32, pixels);
            IntPtr hMask = CreateBitmap(32, 32, 1, 1, new byte[32 * 4]);
            if (hColor == IntPtr.Zero || hMask == IntPtr.Zero)
            {
                if (hColor != IntPtr.Zero) DeleteObject(hColor);
                if (hMask != IntPtr.Zero) DeleteObject(hMask);
                return IntPtr.Zero;
            }

            var iconInfo = new ICONINFO
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmMask = hMask,
                hbmColor = hColor
            };
            IntPtr hIcon = CreateIconIndirect(ref iconInfo);
            DeleteObject(hColor);
            DeleteObject(hMask);
            return hIcon;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MENUITEMINFOW
    {
        public uint cbSize;
        public uint fMask;
        public uint fType;
        public uint fState;
        public uint wID;
        public IntPtr hSubMenu;
        public IntPtr hbmpChecked;
        public IntPtr hbmpUnchecked;
        public IntPtr dwItemData;
        public string? dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool InsertMenuItemW(IntPtr hMenu, uint item, bool fByPosition, ref MENUITEMINFOW lpmi);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(
        IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool EndMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[]? lpBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
