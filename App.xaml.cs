using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;
using ZapretFK.Services;
using ZapretFK.ViewModels;
using ZapretFK.Views;

namespace ZapretFK;

public partial class App : Application
{
    private const uint FR_PRIVATE = 16u;
    private const int SW_RESTORE = 9;
    private const uint WM_SETICON = 0x0080;
    private const int ICON_SMALL = 0;
    private const int ICON_BIG = 1;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;
    private const string SingleInstanceMutexName = @"Local\ZapretFK_SingleInstance_Mutex";
    private const string ShowWindowEventName = @"Local\ZapretFK_ShowWindow_Event";

    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _showWindowEvent;
    private static volatile bool _isExiting;
    private static IntPtr _windowSmallIcon;
    private static IntPtr _windowBigIcon;

    public static Window? MainWindow { get; private set; }
    public static TrayIconService? TrayService { get; private set; }

    public static MainViewModel MainViewModel { get; } = new MainViewModel();

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int AddFontResourceEx(string lpszFilename, uint fl, nint pdv);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string lpszName, uint uType, int cxDesired, int cyDesired, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public App()
    {
        SystemThemeHelper.EnableDarkAwareNativeUi();
        InitializeComponent();
        UnhandledException += (_, args) => args.Handled = true;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs e)
    {
        string[] cmdArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        bool isAuditMode = cmdArgs.Any(a => a.Equals("--audit-mode", StringComparison.OrdinalIgnoreCase));
        bool isAutostartLaunch = cmdArgs.Any(a =>
            a.Equals("--tray", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        bool isNoElevate = isAuditMode || isAutostartLaunch || cmdArgs.Any(a =>
            a.Equals("--no-elevate", StringComparison.OrdinalIgnoreCase));
        bool alreadyTriedElevate = cmdArgs.Any(a =>
            a.Equals("--elevated-tried", StringComparison.OrdinalIgnoreCase));

        if (!isNoElevate && !alreadyTriedElevate && !ProcessRunner.IsAdministrator())
        {
            string[] relaunchArgs = [.. cmdArgs, "--elevated-tried"];
            if (ProcessRunner.TryRelaunchAsAdmin(relaunchArgs))
            {
                Environment.Exit(0);
                return;
            }
        }

        string mutexName = isAuditMode ? @"Local\ZapretFK_AuditInstance_Mutex" : SingleInstanceMutexName;
        _singleInstanceMutex = new Mutex(initiallyOwned: true, mutexName, out bool isFirstInstance);
        if (!isFirstInstance && !isAuditMode)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out EventWaitHandle? existingEvt))
                {
                    existingEvt.Set();
                    existingEvt.Dispose();
                }
            }
            catch
            {
            }
            Environment.Exit(0);
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);

        RegisterBundledFonts();

        MainWindow = new Window
        {
            Title = "Zapret FK"
        };

        MainWindow.ExtendsContentIntoTitleBar = true;

        var frame = new Frame
        {
            Background = new SolidColorBrush(Colors.Transparent),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI")
        };
        MainWindow.Content = frame;
        frame.ActualThemeChanged += (_, _) =>
        {
            UpdateTitleBarCaptionColors();
            MainPage.ApplyThemeSurfaceIfLoaded();
        };

        SetAppTheme(MainViewModel.ThemeIndex switch
        {
            1 => ElementTheme.Dark,
            2 => ElementTheme.Light,
            _ => ElementTheme.Default
        });

        frame.Navigate(typeof(MainPage), e.Arguments);

        bool startHidden = isAutostartLaunch && MainViewModel.StartMinimized;

        AppWindow? appWindow = MainWindow.AppWindow;
        if (appWindow != null)
        {
            appWindow.Title = "Zapret FK";
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app-icon.ico");
            if (File.Exists(icoPath))
            {
                appWindow.SetIcon(icoPath);
                ApplyWin32WindowIcons(WindowNative.GetWindowHandle(MainWindow), icoPath);
            }

            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = 920;
                presenter.PreferredMinimumHeight = 650;
            }

            appWindow.Resize(new SizeInt32(1080, 720));
            UpdateTitleBarCaptionColors();

            appWindow.Closing += (_, closingArgs) =>
            {
                if (!_isExiting && MainViewModel.MinimizeToTrayOnClose)
                {
                    closingArgs.Cancel = true;
                    SetWindowVisibility(false);
                    return;
                }

                CleanupBeforeExit();
            };
        }

        if (startHidden && appWindow != null)
        {
            appWindow.Hide();
            ScheduleTrayMemoryTrim();
        }
        else
        {
            MainWindow.Activate();
        }

        DispatcherQueue dq = MainWindow.DispatcherQueue;
        TrayService = new TrayIconService(
            MainViewModel,
            showOrToggleWindow: () => dq.TryEnqueue(ToggleMainWindowVisibility),
            showWindow: () => dq.TryEnqueue(() => SetWindowVisibility(true)),
            navigateSection: tag => dq.TryEnqueue(() => MainPage.RequestSectionNavigation(tag)),
            exitApplication: () => dq.TryEnqueue(ExitApplication));
        TrayService.UpdateStatus(MainViewModel.IsZapretRunning, MainViewModel.IsVpnAlertVisible);

        StartShowWindowEventWatcher(dq);

        _ = System.Threading.Tasks.Task.Run(AutostartService.EnsureStartMenuShortcut);
        _ = MainViewModel.InitializeBackendAsync(dq, SetWindowVisibility);
    }

    public static bool IsMainWindowVisibleAndRestored()
    {
        if (MainWindow?.AppWindow is not AppWindow appWindow)
        {
            return false;
        }

        if (!appWindow.IsVisible)
        {
            return false;
        }

        if (appWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
        {
            return false;
        }

        return true;
    }

    public static void SetWindowVisibility(bool visible)
    {
        if (MainWindow?.AppWindow is not AppWindow appWindow)
        {
            return;
        }

        if (visible)
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(MainWindow);
            appWindow.Show(activateWindow: true);
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, SW_RESTORE);
                SetForegroundWindow(hwnd);
            }
            MainWindow.Activate();
        }
        else
        {
            appWindow.Hide();
            MainPage.TrimInactivePagesOnHide();
            ScheduleTrayMemoryTrim();
        }
    }

    private static void ApplyWin32WindowIcons(IntPtr hwnd, string icoPath)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            if (_windowSmallIcon != IntPtr.Zero) { DestroyIcon(_windowSmallIcon); _windowSmallIcon = IntPtr.Zero; }
            if (_windowBigIcon != IntPtr.Zero) { DestroyIcon(_windowBigIcon); _windowBigIcon = IntPtr.Zero; }

            _windowSmallIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
            _windowBigIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);

            if (_windowSmallIcon != IntPtr.Zero)
                SendMessageW(hwnd, WM_SETICON, (IntPtr)ICON_SMALL, _windowSmallIcon);
            if (_windowBigIcon != IntPtr.Zero)
                SendMessageW(hwnd, WM_SETICON, (IntPtr)ICON_BIG, _windowBigIcon);
        }
        catch
        {
        }
    }

    private static void ScheduleTrayMemoryTrim()
    {
        IntPtr hwnd = MainWindow != null ? WindowNative.GetWindowHandle(MainWindow) : IntPtr.Zero;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            await System.Threading.Tasks.Task.Delay(450).ConfigureAwait(false);
            if (_isExiting) return;
            if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd))
            {
                return;
            }

            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                EmptyWorkingSet(System.Diagnostics.Process.GetCurrentProcess().Handle);
            }
            catch
            {
            }
        });
    }

    public static void ToggleMainWindowVisibility()
    {
        if (MainWindow == null)
        {
            return;
        }

        IntPtr hwnd = WindowNative.GetWindowHandle(MainWindow);
        bool isVisible = hwnd != IntPtr.Zero && IsWindowVisible(hwnd);
        SetWindowVisibility(!isVisible);
    }

    public static void ExitApplication()
    {
        _isExiting = true;
        CleanupBeforeExit();
        Current.Exit();
    }

    private static void CleanupBeforeExit()
    {
        try { TrayService?.Dispose(); } catch { }
        TrayService = null;
        try { MainViewModel.Winws.StopManagedChildOnExit(); } catch { }
        try { MainViewModel.ShutdownBackendServices(); } catch { }
        try { _showWindowEvent?.Set(); _showWindowEvent?.Dispose(); } catch { }
        _showWindowEvent = null;
        try { _singleInstanceMutex?.ReleaseMutex(); _singleInstanceMutex?.Dispose(); } catch { }
        _singleInstanceMutex = null;
        try { if (_windowSmallIcon != IntPtr.Zero) { DestroyIcon(_windowSmallIcon); _windowSmallIcon = IntPtr.Zero; } } catch { }
        try { if (_windowBigIcon != IntPtr.Zero) { DestroyIcon(_windowBigIcon); _windowBigIcon = IntPtr.Zero; } } catch { }
    }

    private static void StartShowWindowEventWatcher(DispatcherQueue dq)
    {
        EventWaitHandle? evt = _showWindowEvent;
        if (evt == null)
        {
            return;
        }

        var watcherThread = new Thread(() =>
        {
            while (!_isExiting && _showWindowEvent != null)
            {
                try
                {
                    if (!evt.WaitOne())
                    {
                        break;
                    }
                    if (_isExiting)
                    {
                        break;
                    }
                    dq.TryEnqueue(() => SetWindowVisibility(true));
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "ZapretFKShowWatcher"
        };
        watcherThread.Start();
    }

    public static void SetAppTheme(ElementTheme theme)
    {
        if (MainWindow?.Content is FrameworkElement root)
        {
            root.RequestedTheme = theme;
            UpdateTitleBarCaptionColors();
            MainPage.ApplyThemeSurfaceIfLoaded();
        }
    }

    public static Brush GetThemeBrush(string key)
    {
        bool isDark = MainWindow?.Content is FrameworkElement root
            ? root.ActualTheme == ElementTheme.Dark
            : Current.RequestedTheme == ApplicationTheme.Dark;

        string dictKey = isDark ? "Dark" : "Light";
        string lookupKey = key switch
        {
            "TextFillColorPrimaryBrush" => "AppTextPrimaryBrush",
            "TextFillColorSecondaryBrush" => "AppTextSecondaryBrush",
            "TextFillColorTertiaryBrush" => "AppTextTertiaryBrush",
            _ => key
        };

        if (TryGetThemeBrushRecursive(Current.Resources, dictKey, lookupKey, out Brush? mappedBrush) && mappedBrush != null)
        {
            return mappedBrush;
        }

        if (lookupKey != key &&
            TryGetThemeBrushRecursive(Current.Resources, dictKey, key, out Brush? directThemeBrush) &&
            directThemeBrush != null)
        {
            return directThemeBrush;
        }

        if (Current.Resources.TryGetValue(key, out object? res) && res is Brush brush)
        {
            return brush;
        }

        return new SolidColorBrush(isDark ? Colors.White : Colors.Black);
    }

    private static bool TryGetThemeBrushRecursive(ResourceDictionary rootDict, string dictKey, string key, out Brush? brush)
    {
        if (rootDict.ThemeDictionaries.TryGetValue(dictKey, out object? dictObj)
            && dictObj is ResourceDictionary themeDict
            && themeDict.TryGetValue(key, out object? themeRes)
            && themeRes is Brush themeBrush)
        {
            brush = themeBrush;
            return true;
        }

        foreach (ResourceDictionary merged in rootDict.MergedDictionaries)
        {
            if (TryGetThemeBrushRecursive(merged, dictKey, key, out brush))
            {
                return true;
            }
        }

        brush = null;
        return false;
    }

    public static void UpdateTitleBarCaptionColors()
    {
        if (MainWindow?.AppWindow?.TitleBar is not AppWindowTitleBar titleBar)
        {
            return;
        }

        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        bool isDark = MainWindow.Content is FrameworkElement root
            ? root.ActualTheme == ElementTheme.Dark
            : Current.RequestedTheme == ApplicationTheme.Dark;

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            titleBar.ButtonForegroundColor = Colors.White;
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(200, 255, 255, 255);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(140, 255, 255, 255);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(20, 255, 255, 255);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(30, 255, 255, 255);
        }
        else
        {
            titleBar.ButtonForegroundColor = Colors.Black;
            titleBar.ButtonHoverForegroundColor = Colors.Black;
            titleBar.ButtonPressedForegroundColor = Color.FromArgb(200, 0, 0, 0);
            titleBar.ButtonInactiveForegroundColor = Color.FromArgb(140, 0, 0, 0);
            titleBar.ButtonHoverBackgroundColor = Color.FromArgb(15, 0, 0, 0);
            titleBar.ButtonPressedBackgroundColor = Color.FromArgb(25, 0, 0, 0);
        }
    }

    public static void SetHardwareAcceleration(bool enabled)
    {
        MainPage.ApplyThemeSurfaceIfLoaded();
    }

    private static void RegisterBundledFonts()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
            if (Directory.Exists(path))
            {
                foreach (string filename in Directory.GetFiles(path, "*.ttf"))
                {
                    AddFontResourceEx(filename, FR_PRIVATE, IntPtr.Zero);
                }
            }
        }
        catch
        {
        }
    }
}
