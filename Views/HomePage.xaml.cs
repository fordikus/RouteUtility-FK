using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using WinRT.Interop;
using ZapretFK.Services;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class HomePage : Page
{
    private int _currentTabIndex;
    private int _gameFilterIndex;
    private int _ipSetFilterIndex = 0;
    private bool _autoSelectFullMode;
    private bool? _lastExpandedLayout;
    private bool _smoothScrollAttached;
    private ElementTheme _lastAppliedTheme = ElementTheme.Default;

    public MainViewModel ViewModel => App.MainViewModel;

    public HomePage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnHomeSizeChanged;
        ActualThemeChanged += (_, _) => DispatcherQueue?.TryEnqueue(RefreshThemeDependentVisuals);
    }

    public void OnPageActivated()
    {
        ApplyResponsiveLayout(ActualWidth, ActualHeight);
    }

    private void OnHomeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (MainPage.IsSidebarAnimating)
        {
            return;
        }
        ApplyResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
    }

    private void ApplyResponsiveLayout(double width, double height)
    {
        if (LeftColumnDef == null || LeftRow0 == null || LeftRow1 == null || LeftRow2 == null ||
            RightRow0 == null || RightRow1 == null || DomainEditorBorder == null || width <= 0 || height <= 0)
        {
            return;
        }

        bool isExpanded = width >= 1100.0 && height >= 760.0;
        if (isExpanded)
        {
            double effectiveWidth = Math.Min(width, 1380.0);
            double targetLeft = Math.Clamp(effectiveWidth * 0.33, 390.0, 446.0);
            if (!LeftColumnDef.Width.IsAbsolute || Math.Abs(LeftColumnDef.Width.Value - targetLeft) >= 1.0)
            {
                LeftColumnDef.Width = new GridLength(targetLeft);
            }
        }

        if (_lastExpandedLayout == isExpanded)
        {
            return;
        }
        _lastExpandedLayout = isExpanded;

        if (!isExpanded)
        {
            LeftColumnDef.Width = new GridLength(366.0);
            LeftRow0.Height = GridLength.Auto;
            LeftRow1.Height = new GridLength(1.0, GridUnitType.Star);
            LeftRow2.Height = new GridLength(1.0, GridUnitType.Star);
            RightRow0.Height = GridLength.Auto;
            RightRow1.Height = new GridLength(1.0, GridUnitType.Star);
            DomainEditorBorder.Height = 162.0;
        }
        else
        {
            // Keep Hero/Strategy/Filters tightly packed (no hollow internal gaps in fullscreen)
            LeftRow0.Height = GridLength.Auto;
            LeftRow1.Height = GridLength.Auto;
            LeftRow2.Height = GridLength.Auto;
            RightRow0.Height = new GridLength(1.30, GridUnitType.Star);
            RightRow1.Height = new GridLength(1.0, GridUnitType.Star);
            DomainEditorBorder.Height = double.NaN;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_smoothScrollAttached)
        {
            _smoothScrollAttached = true;
            SmoothScrollHelper.AttachDescendant(DomainEditorBox, pixelsPerNotch: 68.0);
            SmoothScrollHelper.AttachComboBox(StrategyComboBox, pixelsPerNotch: 64.0);
            SmoothScrollHelper.Attach(LogScrollViewer, pixelsPerNotch: 68.0);
        }

        ViewModel.LogItems.CollectionChanged -= LogItems_CollectionChanged;
        ViewModel.LogItems.CollectionChanged += LogItems_CollectionChanged;

        ApplyResponsiveLayout(ActualWidth, ActualHeight);
        _currentTabIndex = ViewModel.SelectedListTabIndex;
        _gameFilterIndex = ViewModel.GameFilterIndex;
        _ipSetFilterIndex = ViewModel.IpSetFilterIndex;
        _autoSelectFullMode = ViewModel.AutoSelectFullMode;
        UpdateTabIndicator(_currentTabIndex, animate: false);
        UpdateGameFilterIndicator(_gameFilterIndex, animate: false);
        UpdateIpSetFilterIndicator(_ipSetFilterIndex, animate: false);
        UpdateAutoSelectModeIndicator(_autoSelectFullMode, animate: false);
        AnimatePadlockState(ViewModel.IsZapretRunning, animate: false);

        MainPage.SidebarAnimationStarted -= OnSidebarAnimationStarted;
        MainPage.SidebarAnimationStarted += OnSidebarAnimationStarted;
        MainPage.SidebarAnimationSettled -= OnSidebarAnimationSettled;
        MainPage.SidebarAnimationSettled += OnSidebarAnimationSettled;

        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;

        if (_lastAppliedTheme != ActualTheme)
        {
            RefreshThemeDependentVisuals();
        }
    }

    private void OnSidebarAnimationStarted()
    {
    }

    private void OnSidebarAnimationSettled()
    {
        ApplyResponsiveLayout(ActualWidth, ActualHeight);
        UpdateTabIndicator(_currentTabIndex, animate: false);
        UpdateGameFilterIndicator(_gameFilterIndex, animate: false);
        UpdateIpSetFilterIndicator(_ipSetFilterIndex, animate: false);
        UpdateAutoSelectModeIndicator(_autoSelectFullMode, animate: false);
    }

    private void RefreshThemeDependentVisuals()
    {
        _lastAppliedTheme = ActualTheme;
        UpdateTabIndicator(_currentTabIndex, animate: false);
        UpdateGameFilterIndicator(_gameFilterIndex, animate: false);
        UpdateIpSetFilterIndicator(_ipSetFilterIndex, animate: false);
        UpdateAutoSelectModeIndicator(_autoSelectFullMode, animate: false);

        if (DomainEditorBox != null)
        {
            DomainEditorBox.RequestedTheme = ActualTheme == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
            DomainEditorBox.RequestedTheme = ActualTheme;
            DomainEditorBox.Foreground = App.GetThemeBrush("TextFillColorPrimaryBrush");
        }

        if (LogItemsControl != null)
        {
            double offset = LogScrollViewer?.VerticalOffset ?? 0.0;
            LogItemsControl.ItemsSource = null;
            LogItemsControl.ItemsSource = ViewModel.LogItems;
            if (LogScrollViewer != null && offset > 0.0)
            {
                DispatcherQueue?.TryEnqueue(() => LogScrollViewer?.ChangeView(null, offset, null, disableAnimation: true));
            }
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        MainPage.SidebarAnimationStarted -= OnSidebarAnimationStarted;
        MainPage.SidebarAnimationSettled -= OnSidebarAnimationSettled;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.LogItems.CollectionChanged -= LogItems_CollectionChanged;
    }

    private void LogItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (LogScrollViewer == null || e.Action != NotifyCollectionChangedAction.Add)
        {
            return;
        }

        bool wasNearBottom = LogScrollViewer.ScrollableHeight <= 1.0 ||
            (LogScrollViewer.ScrollableHeight - LogScrollViewer.VerticalOffset) < 48.0;

        if (wasNearBottom)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (LogScrollViewer != null)
                {
                    LogScrollViewer.ChangeView(null, LogScrollViewer.ScrollableHeight, null, disableAnimation: !ViewModel.HardwareAcceleration);
                }
            });
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsZapretRunning))
        {
            AnimatePadlockState(ViewModel.IsZapretRunning, animate: true);
        }
        else if (e.PropertyName == nameof(MainViewModel.GameFilterIndex) && _gameFilterIndex != ViewModel.GameFilterIndex)
        {
            _gameFilterIndex = ViewModel.GameFilterIndex;
            UpdateGameFilterIndicator(_gameFilterIndex, animate: true);
        }
        else if (e.PropertyName == nameof(MainViewModel.IpSetFilterIndex) && _ipSetFilterIndex != ViewModel.IpSetFilterIndex)
        {
            _ipSetFilterIndex = ViewModel.IpSetFilterIndex;
            UpdateIpSetFilterIndicator(_ipSetFilterIndex, animate: true);
        }
        else if (e.PropertyName == nameof(MainViewModel.AutoSelectFullMode) && _autoSelectFullMode != ViewModel.AutoSelectFullMode)
        {
            _autoSelectFullMode = ViewModel.AutoSelectFullMode;
            UpdateAutoSelectModeIndicator(_autoSelectFullMode, animate: true);
        }
    }

    private void AnimatePadlockState(bool running, bool animate)
    {
        if (PadlockActiveBody == null || PadlockOpenShackle == null || PadlockClosedShackle == null)
        {
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(PadlockOpenShackle, true);
        Visual openVisual = ElementCompositionPreview.GetElementVisual(PadlockOpenShackle);
        Visual closedVisual = ElementCompositionPreview.GetElementVisual(PadlockClosedShackle);
        Visual bodyVisual = ElementCompositionPreview.GetElementVisual(PadlockActiveBody);
        Compositor compositor = openVisual.Compositor;

        float targetActiveOpacity = running ? 1.0f : 0.0f;
        float targetClosedOpacity = running ? 0.0f : 1.0f;
        Vector3 targetOpenOffset = running ? Vector3.Zero : new Vector3(0.0f, 4.5f, 0.0f);

        if (!animate)
        {
            bodyVisual.StopAnimation("Opacity");
            openVisual.StopAnimation("Opacity");
            openVisual.StopAnimation("Translation");
            closedVisual.StopAnimation("Opacity");

            bodyVisual.Opacity = targetActiveOpacity;
            openVisual.Opacity = targetActiveOpacity;
            openVisual.Properties.InsertVector3("Translation", targetOpenOffset);
            closedVisual.Opacity = targetClosedOpacity;
            return;
        }

        CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.16f, 1.00f),
            new Vector2(0.30f, 1.00f));
        TimeSpan duration = TimeSpan.FromMilliseconds(260);

        ScalarKeyFrameAnimation bodyAnim = compositor.CreateScalarKeyFrameAnimation();
        bodyAnim.InsertKeyFrame(1.0f, targetActiveOpacity, ease);
        bodyAnim.Duration = duration;

        ScalarKeyFrameAnimation openOpacityAnim = compositor.CreateScalarKeyFrameAnimation();
        openOpacityAnim.InsertKeyFrame(1.0f, targetActiveOpacity, ease);
        openOpacityAnim.Duration = TimeSpan.FromMilliseconds(running ? 220 : 160);

        Vector3KeyFrameAnimation openMoveAnim = compositor.CreateVector3KeyFrameAnimation();
        openMoveAnim.InsertKeyFrame(1.0f, targetOpenOffset, ease);
        openMoveAnim.Duration = duration;

        ScalarKeyFrameAnimation closedOpacityAnim = compositor.CreateScalarKeyFrameAnimation();
        closedOpacityAnim.InsertKeyFrame(1.0f, targetClosedOpacity, ease);
        closedOpacityAnim.Duration = TimeSpan.FromMilliseconds(running ? 140 : 220);

        bodyVisual.StartAnimation("Opacity", bodyAnim);
        openVisual.StartAnimation("Opacity", openOpacityAnim);
        openVisual.StartAnimation("Translation", openMoveAnim);
        closedVisual.StartAnimation("Opacity", closedOpacityAnim);
    }

    private void TabContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateTabIndicator(_currentTabIndex, animate: false, overrideWidth: e.NewSize.Width);

    private void BtnTab0_Click(object sender, RoutedEventArgs e) => SwitchTab(0);
    private void BtnTab1_Click(object sender, RoutedEventArgs e) => SwitchTab(1);
    private void BtnTab2_Click(object sender, RoutedEventArgs e) => SwitchTab(2);

    private void SwitchTab(int index)
    {
        if (_currentTabIndex == index)
        {
            return;
        }

        _currentTabIndex = index;
        UpdateTabIndicator(index, animate: true);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            ViewModel.SelectListTabCommand.Execute(index.ToString());
        });
    }

    private void UpdateTabIndicator(int index, bool animate, double? overrideWidth = null)
    {
        if (TabContainer == null || TabIndicator == null)
        {
            return;
        }

        double width = overrideWidth is > 6.0
            ? overrideWidth.Value
            : (TabInnerGrid != null && TabInnerGrid.ActualWidth > 0.0
                ? TabInnerGrid.ActualWidth
                : Math.Max(0.0, TabContainer.ActualWidth - 8.0));

        if (width <= 6.0)
        {
            return;
        }

        double itemWidth = width / 3.0;
        TabIndicator.Width = itemWidth;
        AnimatePillGpu(TabIndicator, index * itemWidth, animate);

        if (overrideWidth != null)
        {
            return;
        }

        Brush active = App.GetThemeBrush("SegmentedActiveTextBrush");
        Brush inactive = App.GetThemeBrush("SegmentedInactiveTextBrush");
        UpdateTextVisual(TxtTab0, index == 0, active, inactive);
        UpdateTextVisual(TxtTab1, index == 1, active, inactive);
        UpdateTextVisual(TxtTab2, index == 2, active, inactive);
    }

    private void GameFilterContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateGameFilterIndicator(_gameFilterIndex, animate: false, overrideWidth: e.NewSize.Width);

    private void BtnGame0_Click(object sender, RoutedEventArgs e) => SwitchGameFilter(0);
    private void BtnGame1_Click(object sender, RoutedEventArgs e) => SwitchGameFilter(1);
    private void BtnGame2_Click(object sender, RoutedEventArgs e) => SwitchGameFilter(2);
    private void BtnGame3_Click(object sender, RoutedEventArgs e) => SwitchGameFilter(3);

    private void SwitchGameFilter(int index)
    {
        if (_gameFilterIndex == index)
        {
            return;
        }

        _gameFilterIndex = index;
        ViewModel.GameFilterIndex = index;
        UpdateGameFilterIndicator(index, animate: true);
    }

    private void UpdateGameFilterIndicator(int index, bool animate, double? overrideWidth = null)
    {
        if (GameFilterContainer == null || GameFilterIndicator == null)
        {
            return;
        }

        double width = overrideWidth is > 6.0
            ? overrideWidth.Value
            : (GameFilterInnerGrid != null && GameFilterInnerGrid.ActualWidth > 0.0
                ? GameFilterInnerGrid.ActualWidth
                : Math.Max(0.0, GameFilterContainer.ActualWidth - 8.0));

        if (width <= 6.0)
        {
            return;
        }

        double itemWidth = width / 4.0;
        GameFilterIndicator.Width = itemWidth;
        AnimatePillGpu(GameFilterIndicator, index * itemWidth, animate);

        if (overrideWidth != null)
        {
            return;
        }

        Brush active = App.GetThemeBrush("SegmentedActiveTextBrush");
        Brush inactive = App.GetThemeBrush("SegmentedInactiveTextBrush");
        UpdateTextVisual(TxtGame0, index == 0, active, inactive);
        UpdateTextVisual(TxtGame1, index == 1, active, inactive);
        UpdateTextVisual(TxtGame2, index == 2, active, inactive);
        UpdateTextVisual(TxtGame3, index == 3, active, inactive);
    }

    private void IpSetFilterContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateIpSetFilterIndicator(_ipSetFilterIndex, animate: false, overrideWidth: e.NewSize.Width);

    private void BtnIpSet0_Click(object sender, RoutedEventArgs e) => SwitchIpSetFilter(0);
    private void BtnIpSet1_Click(object sender, RoutedEventArgs e) => SwitchIpSetFilter(1);
    private void BtnIpSet2_Click(object sender, RoutedEventArgs e) => SwitchIpSetFilter(2);

    private void SwitchIpSetFilter(int index)
    {
        if (_ipSetFilterIndex == index)
        {
            return;
        }

        _ipSetFilterIndex = index;
        ViewModel.IpSetFilterIndex = index;
        UpdateIpSetFilterIndicator(index, animate: true);
    }

    private void UpdateIpSetFilterIndicator(int index, bool animate, double? overrideWidth = null)
    {
        if (IpSetFilterContainer == null || IpSetFilterIndicator == null)
        {
            return;
        }

        double width = overrideWidth is > 6.0
            ? overrideWidth.Value
            : (IpSetFilterInnerGrid != null && IpSetFilterInnerGrid.ActualWidth > 0.0
                ? IpSetFilterInnerGrid.ActualWidth
                : Math.Max(0.0, IpSetFilterContainer.ActualWidth - 8.0));

        if (width <= 6.0)
        {
            return;
        }

        double itemWidth = width / 3.0;
        IpSetFilterIndicator.Width = itemWidth;
        AnimatePillGpu(IpSetFilterIndicator, index * itemWidth, animate);

        if (overrideWidth != null)
        {
            return;
        }

        Brush active = App.GetThemeBrush("SegmentedActiveTextBrush");
        Brush inactive = App.GetThemeBrush("SegmentedInactiveTextBrush");
        UpdateTextVisual(TxtIpSet0, index == 0, active, inactive);
        UpdateTextVisual(TxtIpSet1, index == 1, active, inactive);
        UpdateTextVisual(TxtIpSet2, index == 2, active, inactive);
    }

    private static void AnimatePillGpu(UIElement indicator, double targetX, bool animate)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(indicator, true);
        Visual visual = ElementCompositionPreview.GetElementVisual(indicator);

        if (!animate)
        {
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", new Vector3((float)targetX, 0.0f, 0.0f));
            return;
        }

        Compositor compositor = visual.Compositor;
        CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.10f, 0.90f),
            new Vector2(0.20f, 1.00f));

        Vector3KeyFrameAnimation anim = compositor.CreateVector3KeyFrameAnimation();
        anim.InsertKeyFrame(1.0f, new Vector3((float)targetX, 0.0f, 0.0f), ease);
        anim.Duration = TimeSpan.FromMilliseconds(200);
        visual.StartAnimation("Translation", anim);
    }

    private static void UpdateTextVisual(TextBlock? tb, bool isActive, Brush active, Brush inactive)
    {
        if (tb == null)
        {
            return;
        }

        tb.Foreground = isActive ? active : inactive;
        tb.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void AutoSelectModeContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateAutoSelectModeIndicator(_autoSelectFullMode, animate: false, overrideWidth: e.NewSize.Width);

    private void BtnAutoModeQuick_Click(object sender, RoutedEventArgs e) => SwitchAutoSelectMode(false);
    private void BtnAutoModeFull_Click(object sender, RoutedEventArgs e) => SwitchAutoSelectMode(true);

    private void SwitchAutoSelectMode(bool fullMode)
    {
        if (_autoSelectFullMode == fullMode || ViewModel.IsAutoSelectingStrategy)
        {
            return;
        }

        _autoSelectFullMode = fullMode;
        ViewModel.AutoSelectFullMode = fullMode;
        UpdateAutoSelectModeIndicator(fullMode, animate: true);
    }

    private void UpdateAutoSelectModeIndicator(bool fullMode, bool animate, double? overrideWidth = null)
    {
        if (AutoSelectModeContainer == null || AutoSelectModeIndicator == null)
        {
            return;
        }

        double width = overrideWidth is > 6.0
            ? overrideWidth.Value
            : (AutoSelectModeInnerGrid != null && AutoSelectModeInnerGrid.ActualWidth > 0.0
                ? AutoSelectModeInnerGrid.ActualWidth
                : Math.Max(0.0, AutoSelectModeContainer.ActualWidth - 6.0));

        if (width <= 6.0)
        {
            return;
        }

        double itemWidth = width / 2.0;
        AutoSelectModeIndicator.Width = itemWidth;
        AnimatePillGpu(AutoSelectModeIndicator, (fullMode ? 1 : 0) * itemWidth, animate);

        if (overrideWidth != null)
        {
            return;
        }

        Brush active = App.GetThemeBrush("SegmentedActiveTextBrush");
        Brush inactive = App.GetThemeBrush("SegmentedInactiveTextBrush");
        UpdateTextVisual(TxtAutoModeQuick, !fullMode, active, inactive);
        UpdateTextVisual(TxtAutoModeFull, fullMode, active, inactive);
    }

    private void BtnAutoSelect_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.AutoSelectStrategyCommand.CanExecute(null))
        {
            ViewModel.AutoSelectStrategyCommand.Execute(null);
        }
    }

    private void BtnImportDomains_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow == null)
        {
            return;
        }

        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(App.MainWindow);
            string? path = PickTextFileNative(hwnd, isSave: false, defaultFileName: null);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                ViewModel.SearchDomainQuery = string.Empty;
                ViewModel.DomainsRawText = text;
                ViewModel.AppendLog("", $"Импортирован список из файла {Path.GetFileName(path)}", LogLevel.Success);
            }
        }
        catch (Exception ex)
        {
            ViewModel.AppendLog("", $"Ошибка импорта списка: {ex.Message}", LogLevel.Warning);
        }
    }

    private void BtnExportDomains_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow == null)
        {
            return;
        }

        string defaultName = ViewModel.SelectedListTabIndex switch
        {
            1 => "list-exclude.txt",
            2 => "ipset-exclude.txt",
            _ => "list-general.txt"
        };

        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(App.MainWindow);
            string? path = PickTextFileNative(hwnd, isSave: true, defaultFileName: defaultName);
            if (!string.IsNullOrEmpty(path))
            {
                File.WriteAllText(path, ViewModel.DomainsRawText ?? string.Empty, new UTF8Encoding(false));
                ViewModel.AppendLog("", $"Список экспортирован в {Path.GetFileName(path)}", LogLevel.Success);
            }
        }
        catch (Exception ex)
        {
            ViewModel.AppendLog("", $"Ошибка экспорта списка: {ex.Message}", LogLevel.Warning);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileNameW
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public IntPtr lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public IntPtr lpstrInitialDir;
        public IntPtr lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public IntPtr lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public IntPtr lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OpenFileNameW ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetSaveFileNameW(ref OpenFileNameW ofn);

    /// <summary>
    /// Opens a native Win32 file picker so Import/Export works reliably even when Zapret FK runs elevated (Admin).
    /// </summary>
    private static string? PickTextFileNative(IntPtr hwndOwner, bool isSave, string? defaultFileName)
    {
        const int maxChars = 4096;
        const int ofnOverwritePrompt = 0x00000002;
        const int ofnNoChangeDir = 0x00000008;
        const int ofnPathMustExist = 0x00000800;
        const int ofnFileMustExist = 0x00001000;
        const int ofnExplorer = 0x00080000;

        string filter = "Text Documents (*.txt)\0*.txt\0All Files (*.*)\0*.*\0\0";
        IntPtr filterPtr = Marshal.StringToHGlobalUni(filter);
        IntPtr defExtPtr = Marshal.StringToHGlobalUni("txt");
        IntPtr fileBufPtr = Marshal.AllocHGlobal(maxChars * 2);

        try
        {
            byte[] zeroBytes = new byte[maxChars * 2];
            Marshal.Copy(zeroBytes, 0, fileBufPtr, zeroBytes.Length);
            if (!string.IsNullOrEmpty(defaultFileName))
            {
                byte[] nameBytes = Encoding.Unicode.GetBytes(defaultFileName);
                int copyLen = Math.Min(nameBytes.Length, (maxChars - 1) * 2);
                Marshal.Copy(nameBytes, 0, fileBufPtr, copyLen);
            }

            var ofn = new OpenFileNameW
            {
                lStructSize = Marshal.SizeOf<OpenFileNameW>(),
                hwndOwner = hwndOwner,
                lpstrFilter = filterPtr,
                nFilterIndex = 1,
                lpstrFile = fileBufPtr,
                nMaxFile = maxChars,
                lpstrDefExt = defExtPtr,
                Flags = ofnExplorer | ofnNoChangeDir | ofnPathMustExist |
                        (isSave ? ofnOverwritePrompt : ofnFileMustExist)
            };

            bool ok = isSave ? GetSaveFileNameW(ref ofn) : GetOpenFileNameW(ref ofn);
            return ok ? Marshal.PtrToStringUni(fileBufPtr) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(filterPtr);
            Marshal.FreeHGlobal(defExtPtr);
            Marshal.FreeHGlobal(fileBufPtr);
        }
    }
}
