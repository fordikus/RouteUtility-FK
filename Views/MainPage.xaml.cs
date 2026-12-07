using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class MainPage : Page
{
    private const double ExpandedSidebarWidth = 204.0;
    private const double CollapsedSidebarWidth = 56.0;
    private const float SidebarSlideOffset = (float)(ExpandedSidebarWidth - CollapsedSidebarWidth);
    private const double ExpandedHostMarginLeft = 205.0;
    private const double CollapsedHostMarginLeft = 57.0;
    private const double HostMarginTop = 40.0;
    private const double SidebarDurationMs = 280.0;
    private const double NavItemPitch = 42.0;

    public static bool IsSidebarAnimating { get; private set; }
    public static double TargetSidebarWidth { get; private set; } = ExpandedSidebarWidth;
    public static event Action? SidebarAnimationStarted;
    public static event Action? SidebarAnimationSettled;

    private static readonly Dictionary<string, int> TabOrder = new(StringComparer.Ordinal)
    {
        ["Главная"] = 0,
        ["Диагностика"] = 1,
        ["Телеграм прокси"] = 2,
        ["DNS"] = 3,
        ["Hosts"] = 4,
        ["Обновления"] = 5,
        ["Настройки"] = 6,
        ["О приложении"] = 7
    };

    private readonly Dictionary<string, Page> _cachedPages = new(StringComparer.Ordinal);
    private InsetClip? _pagesHostClip;
    private InsetClip? _sidebarClip;
    private Page? _activePage;
    private string _activeTag = string.Empty;
    private int _currentNavIndex;
    private int _navAnimSeq;
    private int _sidebarAnimSeq;
    private bool _isSidebarExpanded = true;
    private bool _isHamburgerPressed;
    private bool _foreignDialogOpen;
    private int _alertsAnimSeq;
    private Storyboard? _foreignAlertSb;
    private Storyboard? _vpnAlertSb;
    private Storyboard? _conflictAlertSb;
    private double _currentSidebarWidth = ExpandedSidebarWidth;
    private double _sidebarAnimStartW = ExpandedSidebarWidth;
    private double _sidebarAnimTargetW = ExpandedSidebarWidth;
    private long _sidebarAnimStartTicks;
    private EventHandler<object>? _sidebarRenderHandler;

    public MainViewModel ViewModel => App.MainViewModel;

    public static void RequestSectionNavigation(string tag)
    {
        if (App.MainWindow?.Content is Frame frame && frame.Content is MainPage mp)
        {
            mp.NavigateToTag(tag, animate: true);
        }
    }

    public static async Task<bool> RequestForeignZapretDialogAsync(string foreignPath)
    {
        if (App.MainWindow?.Content is Frame frame && frame.Content is MainPage mp)
        {
            return await mp.ShowForeignZapretDialogAsync(foreignPath);
        }
        return false;
    }

    public static void ApplyThemeSurfaceIfLoaded()
    {
        if (App.MainWindow?.Content is Frame frame && frame.Content is MainPage mp)
        {
            mp.ApplyThemeSurface();
        }
    }

    public static void TrimInactivePagesOnHide()
    {
        if (App.MainWindow?.Content is Frame frame && frame.Content is MainPage mp)
        {
            mp.TrimInactiveCachedPages();
        }
    }

    private void TrimInactiveCachedPages()
    {
        if (PagesHost == null || _cachedPages.Count <= 1)
        {
            return;
        }

        var keysToRemove = new List<string>();
        foreach (var kvp in _cachedPages)
        {
            if (!ReferenceEquals(kvp.Value, _activePage))
            {
                keysToRemove.Add(kvp.Key);
            }
        }

        foreach (string key in keysToRemove)
        {
            if (_cachedPages.TryGetValue(key, out Page? page))
            {
                InvokePageDeactivatedHook(page);
                PagesHost.Children.Remove(page);
                _cachedPages.Remove(key);
            }
        }
    }

    public MainPage()
    {
        InitializeComponent();

        ActualThemeChanged += (_, _) =>
        {
            UpdateNavSelectionVisuals(_currentNavIndex, animate: false);
            ApplyThemeSurface();

            ViewModel.PropertyChanged -= ViewModel_SidebarPropertyChanged;
            ViewModel.PropertyChanged += ViewModel_SidebarPropertyChanged;
            SetSidebarAlertImmediate(SidebarForeignWrapper, SidebarForeignZapretCard, ViewModel.IsForeignZapretBannerVisible);
            SetSidebarAlertImmediate(SidebarVpnWrapper, SidebarVpnCard, ViewModel.IsVpnAlertVisible);
            SetSidebarAlertImmediate(SidebarConflictWrapper, SidebarConflictCard, ViewModel.IsSystemConflictBannerVisible);
        };

        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_SidebarPropertyChanged;

        if (BtnTogglePane != null)
        {
            // Hook with handledEventsToo=true because WinUI Button consumes PointerPressed/Released internally
            BtnTogglePane.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(BtnTogglePane_PointerPressed), true);
            BtnTogglePane.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(BtnTogglePane_PointerReleased), true);
            BtnTogglePane.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(BtnTogglePane_PointerReleased), true);
            BtnTogglePane.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(BtnTogglePane_PointerReleased), true);
        }

        Loaded += (_, _) =>
        {
            if (App.MainWindow != null && AppTitleBar != null)
            {
                App.MainWindow.SetTitleBar(AppTitleBar);
            }

            if (MainRootGrid != null)
            {
                Visual rootVis = ElementCompositionPreview.GetElementVisual(MainRootGrid);
                rootVis.Clip = rootVis.Clip as InsetClip ?? rootVis.Compositor.CreateInsetClip(0.0f, 0.0f, 0.0f, 0.0f);
            }

            InitializeSidebarGpuVisuals();

            if (UpperNavGroup != null)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(UpperNavGroup, true);
            }

            if (BrandHeaderContent != null)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(BrandHeaderContent, true);
            }

            if (PagesHost != null)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(PagesHost, true);
                Visual hostVisual = ElementCompositionPreview.GetElementVisual(PagesHost);
                _pagesHostClip = hostVisual.Clip as InsetClip ?? hostVisual.Compositor.CreateInsetClip(0.0f, 0.0f, 0.0f, 0.0f);
                hostVisual.Clip = _pagesHostClip;
            }

            if (string.IsNullOrEmpty(_activeTag))
            {
                _currentNavIndex = 0;
                NavigateToTag("Главная", animate: false);
                UpdateNavSelectionVisuals(0, animate: false);
            }

            ApplyThemeSurface();

            ViewModel.PropertyChanged -= ViewModel_SidebarPropertyChanged;
            ViewModel.PropertyChanged += ViewModel_SidebarPropertyChanged;
            SetSidebarAlertImmediate(SidebarForeignWrapper, SidebarForeignZapretCard, ViewModel.IsForeignZapretBannerVisible);
            SetSidebarAlertImmediate(SidebarVpnWrapper, SidebarVpnCard, ViewModel.IsVpnAlertVisible);
            SetSidebarAlertImmediate(SidebarConflictWrapper, SidebarConflictCard, ViewModel.IsSystemConflictBannerVisible);
        };

        Unloaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= ViewModel_SidebarPropertyChanged;
            StopSidebarRenderLoop();
        };
    }

    private void StopSidebarRenderLoop()
    {
        if (_sidebarRenderHandler != null)
        {
            CompositionTarget.Rendering -= _sidebarRenderHandler;
            _sidebarRenderHandler = null;
        }
    }

    private void BtnTogglePane_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isHamburgerPressed)
        {
            return;
        }
        _isHamburgerPressed = true;
        AnimateHamburgerCompress(0.50f, 110);
    }

    private void BtnTogglePane_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isHamburgerPressed)
        {
            return;
        }
        _isHamburgerPressed = false;
        AnimateHamburgerCompress(1.0f, 160);
    }

    private void BtnTogglePane_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.HardwareAcceleration)
        {
            RunHamburgerClickBounce();
        }
        _isSidebarExpanded = !_isSidebarExpanded;
        AnimateSidebar(_isSidebarExpanded);
    }

    private void AnimateHamburgerCompress(float targetScaleX, int durationMs)
    {
        UIElement?[] bars = [HamBar1, HamBar2, HamBar3];
        if (!ViewModel.HardwareAcceleration)
        {
            foreach (UIElement? bar in bars)
            {
                if (bar == null) continue;
                Visual v = ElementCompositionPreview.GetElementVisual(bar);
                v.StopAnimation("Scale");
                v.CenterPoint = new Vector3(7.5f, 0.5f, 0.0f);
                v.Scale = new Vector3(targetScaleX, 1.0f, 1.0f);
            }
            return;
        }

        for (int i = 0; i < bars.Length; i++)
        {
            UIElement? bar = bars[i];
            if (bar == null) continue;
            Visual v = ElementCompositionPreview.GetElementVisual(bar);
            Compositor c = v.Compositor;
            v.CenterPoint = new Vector3(7.5f, 0.5f, 0.0f);

            CompositionEasingFunction ease = c.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));
            Vector3KeyFrameAnimation anim = c.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(1.0f, new Vector3(targetScaleX, 1.0f, 1.0f), ease);
            anim.DelayTime = TimeSpan.FromMilliseconds(i * 12);
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            v.StartAnimation("Scale", anim);
        }
    }

    private void RunHamburgerClickBounce()
    {
        UIElement?[] bars = [HamBar1, HamBar2, HamBar3];
        for (int i = 0; i < bars.Length; i++)
        {
            UIElement? bar = bars[i];
            if (bar == null) continue;
            Visual v = ElementCompositionPreview.GetElementVisual(bar);
            Compositor c = v.Compositor;
            v.CenterPoint = new Vector3(7.5f, 0.5f, 0.0f);

            CompositionEasingFunction ease = c.CreateCubicBezierEasingFunction(new Vector2(0.20f, 0.90f), new Vector2(0.30f, 1.00f));
            Vector3KeyFrameAnimation anim = c.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(0.00f, new Vector3(0.50f, 1.0f, 1.0f));
            anim.InsertKeyFrame(0.55f, new Vector3(1.08f, 1.0f, 1.0f), ease);
            anim.InsertKeyFrame(1.00f, new Vector3(1.0f, 1.0f, 1.0f), ease);
            anim.DelayTime = TimeSpan.FromMilliseconds(i * 18);
            anim.Duration = TimeSpan.FromMilliseconds(220);
            v.StartAnimation("Scale", anim);
        }
    }

    private void InitializeSidebarGpuVisuals()
    {
        float initialX = _isSidebarExpanded ? SidebarSlideOffset : 0.0f;
        ApplySurfaceTranslationImmediate(initialX);

        if (SidebarPanel != null)
        {
            Visual sidebarVis = ElementCompositionPreview.GetElementVisual(SidebarPanel);
            _sidebarClip = sidebarVis.Clip as InsetClip ?? sidebarVis.Compositor.CreateInsetClip(0.0f, 0.0f, 0.0f, 0.0f);
            sidebarVis.Clip = _sidebarClip;
        }
    }

    private void ApplySurfaceTranslationImmediate(float tx)
    {
        Vector3 pos = new(tx, 0.0f, 0.0f);
        if (ContentSurface != null)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(ContentSurface, true);
            Visual v = ElementCompositionPreview.GetElementVisual(ContentSurface);
            v.StopAnimation("Translation");
            v.Properties.InsertVector3("Translation", pos);
        }
        if (ContentBorderOverlay != null)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(ContentBorderOverlay, true);
            Visual v = ElementCompositionPreview.GetElementVisual(ContentBorderOverlay);
            v.StopAnimation("Translation");
            v.Properties.InsertVector3("Translation", pos);
        }
    }

    private void ApplyPagesHostSlideImmediate(float tx)
    {
        if (PagesHost == null)
        {
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(PagesHost, true);
        Visual v = ElementCompositionPreview.GetElementVisual(PagesHost);
        v.StopAnimation("Translation");
        v.Properties.InsertVector3("Translation", new Vector3(tx, 0.0f, 0.0f));
        if (_pagesHostClip != null)
        {
            _pagesHostClip.LeftInset = 0.0f;
            _pagesHostClip.RightInset = Math.Max(0.0f, tx);
        }
    }

    private void AnimateSidebar(bool expand)
    {
        if (SidebarPanel == null ||
            SidebarColumn == null ||
            ContentSurface == null ||
            ContentBorderOverlay == null ||
            PagesHost == null ||
            UpperNavGroup == null ||
            BrandHeaderContent == null)
        {
            return;
        }

        StopSidebarRenderLoop();

        if (_sidebarClip == null || _pagesHostClip == null)
        {
            InitializeSidebarGpuVisuals();
            if (_pagesHostClip == null)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(PagesHost, true);
                Visual hv = ElementCompositionPreview.GetElementVisual(PagesHost);
                _pagesHostClip = hv.Clip as InsetClip ?? hv.Compositor.CreateInsetClip(0.0f, 0.0f, 0.0f, 0.0f);
                hv.Clip = _pagesHostClip;
            }
        }

        if (_sidebarClip != null)
        {
            _sidebarClip.StopAnimation("RightInset");
            _sidebarClip.RightInset = 0.0f;
        }
        if (_pagesHostClip != null)
        {
            _pagesHostClip.StopAnimation("LeftInset");
            _pagesHostClip.LeftInset = 0.0f;
        }

        int seq = ++_sidebarAnimSeq;
        TextBlock?[] labels = [NavLabel0, NavLabel1, NavLabel2, NavLabel3, NavLabel4, NavLabel5, NavLabel6, NavLabel7];
        double targetW = expand ? ExpandedSidebarWidth : CollapsedSidebarWidth;
        TargetSidebarWidth = targetW;

        if (!ViewModel.HardwareAcceleration)
        {
            ApplySidebarWidthInstant(targetW, expand, labels);
            UpdateSidebarAlertsMode(expand, animate: false);
            IsSidebarAnimating = false;
            SidebarAnimationSettled?.Invoke();
            return;
        }

        IsSidebarAnimating = true;
        _sidebarAnimStartW = SidebarColumn.Width.IsAbsolute ? SidebarColumn.Width.Value : _currentSidebarWidth;
        _sidebarAnimTargetW = targetW;
        _sidebarAnimStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();

        if (expand)
        {
            foreach (TextBlock? lbl in labels)
            {
                if (lbl != null)
                {
                    lbl.Visibility = Visibility.Visible;
                }
            }
            UpdateSidebarAlertsMode(expand: true, animate: true);
        }
        else
        {
            if (SidebarAlertsExpandedPanel != null)
            {
                Visual ev = ElementCompositionPreview.GetElementVisual(SidebarAlertsExpandedPanel);
                ev.StopAnimation("Opacity");
                ScalarKeyFrameAnimation fadeOut = ev.Compositor.CreateScalarKeyFrameAnimation();
                fadeOut.InsertKeyFrame(1.0f, 0.0f);
                fadeOut.Duration = TimeSpan.FromMilliseconds(100);
                ev.StartAnimation("Opacity", fadeOut);
            }
        }

        SidebarAnimationStarted?.Invoke();

        _sidebarRenderHandler = (_, _) =>
        {
            if (seq != _sidebarAnimSeq || SidebarColumn == null || PagesHost == null)
            {
                StopSidebarRenderLoop();
                return;
            }

            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - _sidebarAnimStartTicks) * 1000.0
                / System.Diagnostics.Stopwatch.Frequency;
            double rawT = Math.Clamp(elapsedMs / SidebarDurationMs, 0.0, 1.0);
            // Smooth Win11 Cubic-Out easing: 1 - (1 - t)^3
            double inv = 1.0 - rawT;
            double eased = 1.0 - (inv * inv * inv);

            double curW = _sidebarAnimStartW + ((_sidebarAnimTargetW - _sidebarAnimStartW) * eased);
            _currentSidebarWidth = curW;

            float slideX = (float)(curW - CollapsedSidebarWidth);
            SidebarColumn.Width = new GridLength(curW);
            PagesHost.Margin = new Thickness(curW + 1.0, HostMarginTop, 0.0, 0.0);
            ApplySurfaceTranslationImmediate(slideX);

            double normExpand = Math.Clamp((curW - CollapsedSidebarWidth) / (ExpandedSidebarWidth - CollapsedSidebarWidth), 0.0, 1.0);
            float labelOpacity = expand
                ? (float)Math.Clamp((normExpand - 0.18) / 0.82, 0.0, 1.0)
                : (float)Math.Clamp(normExpand / 0.72, 0.0, 1.0);

            foreach (TextBlock? lbl in labels)
            {
                if (lbl == null) continue;
                Visual lv = ElementCompositionPreview.GetElementVisual(lbl);
                lv.StopAnimation("Opacity");
                lv.Opacity = labelOpacity;
            }

            if (rawT >= 1.0)
            {
                StopSidebarRenderLoop();
                ApplySidebarWidthInstant(_sidebarAnimTargetW, expand, labels);
                if (!expand)
                {
                    UpdateSidebarAlertsMode(expand: false, animate: true);
                }
                IsSidebarAnimating = false;
                SidebarAnimationSettled?.Invoke();
            }
        };

        CompositionTarget.Rendering += _sidebarRenderHandler;

        if (BtnTogglePane != null)
        {
            ToolTipService.SetToolTip(BtnTogglePane, expand
                ? ViewModel.L("Свернуть меню", "Collapse menu")
                : ViewModel.L("Развернуть меню", "Expand menu"));
        }
    }

    private void ApplySidebarWidthInstant(double w, bool expand, TextBlock?[] labels)
    {
        _currentSidebarWidth = w;
        SidebarColumn.Width = new GridLength(w);
        PagesHost.Margin = new Thickness(w + 1.0, HostMarginTop, 0.0, 0.0);
        ApplySurfaceTranslationImmediate((float)(w - CollapsedSidebarWidth));
        ResetPagesHostSlideTransform();

        foreach (TextBlock? lbl in labels)
        {
            if (lbl == null) continue;
            Visual lv = ElementCompositionPreview.GetElementVisual(lbl);
            lv.StopAnimation("Opacity");
            lv.Opacity = expand ? 1.0f : 0.0f;
            lbl.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        }

        if (BtnTogglePane != null)
        {
            ToolTipService.SetToolTip(BtnTogglePane, expand
                ? ViewModel.L("Свернуть меню", "Collapse menu")
                : ViewModel.L("Развернуть меню", "Expand menu"));
        }
    }

    private void UpdateSidebarAlertsMode(bool expand, bool animate)
    {
        if (SidebarAlertsExpandedPanel == null || SidebarAlertsCompactPanel == null)
        {
            return;
        }

        int seq = ++_alertsAnimSeq;
        if (expand)
        {
            SidebarAlertsCompactPanel.Visibility = Visibility.Collapsed;
            SidebarAlertsExpandedPanel.Visibility = Visibility.Visible;
            if (animate)
            {
                Visual ev = ElementCompositionPreview.GetElementVisual(SidebarAlertsExpandedPanel);
                Compositor c = ev.Compositor;
                CompositionEasingFunction ease = c.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
                ScalarKeyFrameAnimation op = c.CreateScalarKeyFrameAnimation();
                op.InsertKeyFrame(0.0f, 0.0f);
                op.InsertKeyFrame(1.0f, 1.0f, ease);
                op.DelayTime = TimeSpan.FromMilliseconds(60);
                op.Duration = TimeSpan.FromMilliseconds(200);
                ev.StartAnimation("Opacity", op);
            }
            else
            {
                Visual ev = ElementCompositionPreview.GetElementVisual(SidebarAlertsExpandedPanel);
                ev.StopAnimation("Opacity");
                ev.Opacity = 1.0f;
            }
        }
        else
        {
            if (SidebarAlertsExpandedPanel != null)
            {
                Visual ev = ElementCompositionPreview.GetElementVisual(SidebarAlertsExpandedPanel);
                ev.StopAnimation("Opacity");
                ev.Opacity = 0.0f;
                SidebarAlertsExpandedPanel.Visibility = Visibility.Collapsed;
            }
            SidebarAlertsCompactPanel.Visibility = Visibility.Visible;
            Visual cv = ElementCompositionPreview.GetElementVisual(SidebarAlertsCompactPanel);
            cv.StopAnimation("Opacity");
            if (animate)
            {
                CompositionEasingFunction ease = cv.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
                ScalarKeyFrameAnimation fadeIn = cv.Compositor.CreateScalarKeyFrameAnimation();
                fadeIn.InsertKeyFrame(0.0f, 0.0f);
                fadeIn.InsertKeyFrame(1.0f, 1.0f, ease);
                fadeIn.Duration = TimeSpan.FromMilliseconds(150);
                cv.StartAnimation("Opacity", fadeIn);
            }
            else
            {
                cv.Opacity = 1.0f;
            }
        }
    }

    private void SidebarCompactVpnBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_isSidebarExpanded)
        {
            _isSidebarExpanded = true;
            AnimateSidebar(true);
        }
    }

    public void ApplyThemeSurface()
    {
        if (MainRootGrid == null || ContentSurface == null)
        {
            return;
        }

        bool isLight = ActualTheme == ElementTheme.Light;
        MainRootGrid.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(255, 245, 246, 248)
            : Color.FromArgb(255, 25, 25, 25));
        ContentSurface.Background = new SolidColorBrush(isLight
            ? Color.FromArgb(255, 255, 255, 255)
            : Color.FromArgb(255, 31, 31, 34));

        Brush borderBrush = App.GetThemeBrush("SidebarContentBorderBrush");
        ContentSurface.BorderBrush = borderBrush;
        if (ContentBorderOverlay != null)
        {
            ContentBorderOverlay.BorderBrush = borderBrush;
        }
    }

    public async Task<bool> ShowForeignZapretDialogAsync(string foreignPath)
    {
        if (_foreignDialogOpen || XamlRoot == null)
        {
            return false;
        }

        _foreignDialogOpen = true;
        try
        {
            bool en = ViewModel.IsEnglish;
            var bodyPanel = new StackPanel { Spacing = 10 };
            bodyPanel.Children.Add(new TextBlock
            {
                Text = en
                    ? "Another Zapret instance is already running or installed on this system:"
                    : "В системе уже запущен или установлен другой экземпляр Zapret:",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13
            });
            bodyPanel.Children.Add(new Border
            {
                Background = App.GetThemeBrush("FluentCardInnerBackgroundBrush"),
                BorderBrush = App.GetThemeBrush("FluentCardBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Child = new TextBlock
                {
                    Text = foreignPath,
                    FontFamily = Application.Current.Resources["AppMonospaceFont"] as FontFamily
                        ?? new FontFamily("Cascadia Code, Consolas"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true
                }
            });
            bodyPanel.Children.Add(new TextBlock
            {
                Text = en
                    ? "Service startup is paused to avoid WinDivert driver conflicts. Click 'Take control' to cleanly stop the external instance and launch Zapret FK."
                    : "Запуск службы приостановлен во избежание сетевых конфликтов драйвера WinDivert. Нажмите «Взять управление», чтобы корректно остановить стороннюю копию и запустить Zapret FK.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
                Foreground = App.GetThemeBrush("TextFillColorSecondaryBrush")
            });

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = en ? "External Zapret Detected" : "Обнаружен сторонний Zapret",
                Content = bodyPanel,
                PrimaryButtonText = en ? "Take control" : "Взять управление",
                CloseButtonText = en ? "Ignore" : "Игнорировать",
                DefaultButton = ContentDialogButton.Primary
            };

            ContentDialogResult res = await dialog.ShowAsync();
            return res == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
        finally
        {
            _foreignDialogOpen = false;
        }
    }

    private void ResetPagesHostSlideTransform()
    {
        if (PagesHost == null)
        {
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(PagesHost, true);
        Visual hostVis = ElementCompositionPreview.GetElementVisual(PagesHost);
        hostVis.StopAnimation("Translation");
        hostVis.Properties.InsertVector3("Translation", Vector3.Zero);
        if (_pagesHostClip != null)
        {
            _pagesHostClip.StopAnimation("LeftInset");
            _pagesHostClip.LeftInset = 0.0f;
            _pagesHostClip.RightInset = 0.0f;
        }
    }

    private void NavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string tag)
        {
            NavigateToTag(tag);
        }
    }

    public void NavigateToTag(string tag, bool animate = true)
    {
        if (PagesHost == null || string.Equals(_activeTag, tag, StringComparison.Ordinal))
        {
            return;
        }

        if (string.Equals(_activeTag, "Hosts", StringComparison.Ordinal))
        {
            _ = ViewModel.FlushPendingHostsSaveAsync(allowElevationPrompt: true);
        }

        int nextIndex = TabOrder.TryGetValue(tag, out int idx) ? idx : 0;
        float startY = nextIndex < _currentNavIndex ? 18.0f : -18.0f;
        _currentNavIndex = nextIndex;
        _activeTag = tag;

        UpdateNavSelectionVisuals(nextIndex, animate: animate && ViewModel.HardwareAcceleration);

        Page? previousPage = _activePage;
        Page nextPage = GetOrCreatePage(tag, startHidden: false);
        _activePage = nextPage;

        if (previousPage != null && !ReferenceEquals(previousPage, nextPage))
        {
            Visual prevVis = ElementCompositionPreview.GetElementVisual(previousPage);
            prevVis.StopAnimation("Translation");
            prevVis.StopAnimation("Opacity");
            previousPage.Visibility = Visibility.Collapsed;
            previousPage.IsHitTestVisible = false;
            InvokePageDeactivatedHook(previousPage);
        }

        nextPage.Visibility = Visibility.Visible;
        nextPage.IsHitTestVisible = true;
        Canvas.SetZIndex(nextPage, 1);
        InvokePageActivatedHook(nextPage);

        ElementCompositionPreview.SetIsTranslationEnabled(nextPage, true);
        Visual nextVis = ElementCompositionPreview.GetElementVisual(nextPage);
        nextVis.StopAnimation("Translation");
        nextVis.StopAnimation("Opacity");

        if (!animate || !ViewModel.HardwareAcceleration)
        {
            nextVis.Opacity = 1.0f;
            nextVis.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }

        int animSeq = ++_navAnimSeq;
        Compositor compositor = nextVis.Compositor;
        nextVis.Opacity = 0.0f;
        nextVis.Properties.InsertVector3("Translation", new Vector3(0.0f, startY, 0.0f));

        void RunGpuSlide()
        {
            if (animSeq != _navAnimSeq || !ReferenceEquals(_activePage, nextPage))
            {
                return;
            }

            CompositionEasingFunction decelEase = compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.16f, 1.00f),
                new Vector2(0.30f, 1.00f));

            Vector3KeyFrameAnimation translateAnim = compositor.CreateVector3KeyFrameAnimation();
            translateAnim.InsertKeyFrame(0.0f, new Vector3(0.0f, startY, 0.0f));
            translateAnim.InsertKeyFrame(1.0f, Vector3.Zero, decelEase);
            translateAnim.Duration = TimeSpan.FromMilliseconds(210);

            ScalarKeyFrameAnimation opacityAnim = compositor.CreateScalarKeyFrameAnimation();
            opacityAnim.InsertKeyFrame(0.0f, 0.0f);
            opacityAnim.InsertKeyFrame(1.0f, 1.0f, decelEase);
            opacityAnim.Duration = TimeSpan.FromMilliseconds(160);

            nextVis.StartAnimation("Translation", translateAnim);
            nextVis.StartAnimation("Opacity", opacityAnim);
        }

        if (nextPage.IsLoaded)
        {
            DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Normal, RunGpuSlide);
        }
        else
        {
            void OnLoaded(object s, RoutedEventArgs args)
            {
                nextPage.Loaded -= OnLoaded;
                DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Normal, RunGpuSlide);
            }
            nextPage.Loaded += OnLoaded;
        }
    }

    private Page GetOrCreatePage(string tag, bool startHidden)
    {
        if (_cachedPages.TryGetValue(tag, out Page? existing))
        {
            return existing;
        }

        Page page = tag switch
        {
            "Главная" => new HomePage(),
            "Диагностика" => new DiagnosticsPage(),
            "Телеграм прокси" => new TgProxyPage(),
            "DNS" => new DnsPage(),
            "Hosts" => new HostsPage(),
            "Обновления" => new UpdatesPage(),
            "Настройки" => new SettingsPage(),
            "О приложении" => new AboutPage(),
            _ => new HomePage()
        };

        page.HorizontalAlignment = HorizontalAlignment.Stretch;
        page.VerticalAlignment = VerticalAlignment.Stretch;
        if (startHidden)
        {
            page.Visibility = Visibility.Collapsed;
            page.IsHitTestVisible = false;
        }

        _cachedPages[tag] = page;
        PagesHost.Children.Add(page);
        return page;
    }

    private static void InvokePageActivatedHook(Page page)
    {
        switch (page)
        {
            case HomePage hp:
                hp.OnPageActivated();
                break;
            case DiagnosticsPage dp:
                dp.OnPageActivated();
                break;
            case TgProxyPage tp:
                tp.OnPageActivated();
                break;
            case DnsPage dnp:
                dnp.OnPageActivated();
                break;
            case HostsPage hostsp:
                hostsp.OnPageActivated();
                break;
            case UpdatesPage up:
                up.OnPageActivated();
                break;
            case SettingsPage sp:
                sp.OnPageActivated();
                break;
        }
    }

    private static void InvokePageDeactivatedHook(Page page)
    {
        switch (page)
        {
            case DiagnosticsPage dp:
                dp.OnPageDeactivated();
                break;
            case DnsPage dnp:
                dnp.OnPageDeactivated();
                break;
        }
    }

    private void UpdateNavSelectionVisuals(int activeIndex, bool animate)
    {
        Button?[] buttons = [NavBtn0, NavBtn1, NavBtn2, NavBtn3, NavBtn4, NavBtn5, NavBtn6, NavBtn7];
        Brush activeBg = App.GetThemeBrush("SidebarSelectedItemBrush");
        Brush transparentBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] != null)
            {
                buttons[i]!.Background = i == activeIndex ? activeBg : transparentBg;
            }
        }

        if (TopSelectionPill == null || FooterSelectionPill == null)
        {
            return;
        }

        bool isTop = activeIndex <= 5;
        float topY = (float)(Math.Clamp(activeIndex, 0, 5) * NavItemPitch);
        float footerY = (float)(Math.Clamp(activeIndex - 6, 0, 1) * NavItemPitch);

        ElementCompositionPreview.SetIsTranslationEnabled(TopSelectionPill, true);
        ElementCompositionPreview.SetIsTranslationEnabled(FooterSelectionPill, true);
        Visual topVis = ElementCompositionPreview.GetElementVisual(TopSelectionPill);
        Visual footVis = ElementCompositionPreview.GetElementVisual(FooterSelectionPill);

        if (!animate || !ViewModel.HardwareAcceleration)
        {
            topVis.StopAnimation("Translation");
            topVis.StopAnimation("Opacity");
            footVis.StopAnimation("Translation");
            footVis.StopAnimation("Opacity");
            topVis.Opacity = isTop ? 1.0f : 0.0f;
            topVis.Properties.InsertVector3("Translation", new Vector3(0.0f, topY, 0.0f));
            footVis.Opacity = isTop ? 0.0f : 1.0f;
            footVis.Properties.InsertVector3("Translation", new Vector3(0.0f, footerY, 0.0f));
            return;
        }

        Compositor c = topVis.Compositor;
        CompositionEasingFunction ease = c.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));

        if (isTop)
        {
            Vector3KeyFrameAnimation move = c.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1.0f, new Vector3(0.0f, topY, 0.0f), ease);
            move.Duration = TimeSpan.FromMilliseconds(220);
            topVis.StartAnimation("Translation", move);

            ScalarKeyFrameAnimation show = c.CreateScalarKeyFrameAnimation();
            show.InsertKeyFrame(1.0f, 1.0f, ease);
            show.Duration = TimeSpan.FromMilliseconds(160);
            topVis.StartAnimation("Opacity", show);

            ScalarKeyFrameAnimation hide = c.CreateScalarKeyFrameAnimation();
            hide.InsertKeyFrame(1.0f, 0.0f, ease);
            hide.Duration = TimeSpan.FromMilliseconds(120);
            footVis.StartAnimation("Opacity", hide);
        }
        else
        {
            Vector3KeyFrameAnimation move = c.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1.0f, new Vector3(0.0f, footerY, 0.0f), ease);
            move.Duration = TimeSpan.FromMilliseconds(220);
            footVis.StartAnimation("Translation", move);

            ScalarKeyFrameAnimation show = c.CreateScalarKeyFrameAnimation();
            show.InsertKeyFrame(1.0f, 1.0f, ease);
            show.Duration = TimeSpan.FromMilliseconds(160);
            footVis.StartAnimation("Opacity", show);

            ScalarKeyFrameAnimation hide = c.CreateScalarKeyFrameAnimation();
            hide.InsertKeyFrame(1.0f, 0.0f, ease);
            hide.Duration = TimeSpan.FromMilliseconds(120);
            topVis.StartAnimation("Opacity", hide);
        }
    }

    private void ViewModel_SidebarPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsForeignZapretBannerVisible))
        {
            DispatcherQueue?.TryEnqueue(() => AnimateSidebarAlertCard(
                SidebarForeignWrapper,
                SidebarForeignZapretCard,
                ViewModel.IsForeignZapretBannerVisible,
                () => _foreignAlertSb,
                sb => _foreignAlertSb = sb));
        }
        else if (e.PropertyName == nameof(MainViewModel.IsVpnAlertVisible))
        {
            DispatcherQueue?.TryEnqueue(() => AnimateSidebarAlertCard(
                SidebarVpnWrapper,
                SidebarVpnCard,
                ViewModel.IsVpnAlertVisible,
                () => _vpnAlertSb,
                sb => _vpnAlertSb = sb));
        }
        else if (e.PropertyName == nameof(MainViewModel.IsSystemConflictBannerVisible))
        {
            DispatcherQueue?.TryEnqueue(() => AnimateSidebarAlertCard(
                SidebarConflictWrapper,
                SidebarConflictCard,
                ViewModel.IsSystemConflictBannerVisible,
                () => _conflictAlertSb,
                sb => _conflictAlertSb = sb));
        }
    }

    private static void SetSidebarAlertImmediate(Grid? wrapper, Border? card, bool visible)
    {
        if (wrapper == null || card == null)
        {
            return;
        }

        wrapper.Height = double.NaN;
        wrapper.Clip = null;
        wrapper.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        ElementCompositionPreview.SetIsTranslationEnabled(card, true);
        Visual v = ElementCompositionPreview.GetElementVisual(card);
        v.StopAnimation("Opacity");
        v.StopAnimation("Translation");
        v.StopAnimation("Scale");
        v.Opacity = 1.0f;
        v.Scale = Vector3.One;
        v.Properties.InsertVector3("Translation", Vector3.Zero);
    }

    private void AnimateSidebarAlertCard(
        Grid? wrapper,
        Border? card,
        bool visible,
        Func<Storyboard?> getSb,
        Action<Storyboard?> setSb)
    {
        if (wrapper == null || card == null)
        {
            return;
        }

        getSb()?.Stop();
        setSb(null);

        if (!ViewModel.HardwareAcceleration || !_isSidebarExpanded || !IsLoaded)
        {
            SetSidebarAlertImmediate(wrapper, card, visible);
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(card, true);
        Visual v = ElementCompositionPreview.GetElementVisual(card);
        Compositor c = v.Compositor;
        CompositionEasingFunction gpuEase = c.CreateCubicBezierEasingFunction(
            new Vector2(0.16f, 1.00f),
            new Vector2(0.30f, 1.00f));

        if (visible)
        {
            double currentH = wrapper.Visibility == Visibility.Visible && wrapper.ActualHeight > 0
                ? wrapper.ActualHeight
                : 0.0;

            wrapper.Height = double.NaN;
            wrapper.Visibility = Visibility.Visible;
            wrapper.Measure(new Windows.Foundation.Size(188.0, 400.0));
            double targetH = wrapper.DesiredSize.Height;

            if (targetH <= 0.5)
            {
                SetSidebarAlertImmediate(wrapper, card, true);
                return;
            }

            wrapper.Height = currentH;
            v.CenterPoint = new Vector3(94.0f, (float)(targetH / 2.0), 0.0f);

            if (currentH <= 0.5)
            {
                v.Opacity = 0.0f;
                v.Scale = new Vector3(0.96f, 0.96f, 1.0f);
                v.Properties.InsertVector3("Translation", new Vector3(0.0f, -8.0f, 0.0f));
            }

            StartSidebarCardComposition(v, c, gpuEase, 1.0f, Vector3.One, Vector3.Zero, 210, 240);
            StartAlertHeightStoryboard(wrapper, currentH, targetH, 240, getSb, setSb, () =>
            {
                wrapper.Clip = null;
                wrapper.Height = double.NaN;
            });
        }
        else
        {
            if (wrapper.Visibility == Visibility.Collapsed)
            {
                SetSidebarAlertImmediate(wrapper, card, false);
                return;
            }

            double currentH = wrapper.ActualHeight > 0 ? wrapper.ActualHeight : wrapper.DesiredSize.Height;
            if (currentH <= 0.5)
            {
                SetSidebarAlertImmediate(wrapper, card, false);
                return;
            }

            wrapper.Height = currentH;
            v.CenterPoint = new Vector3((float)(card.ActualWidth > 0 ? card.ActualWidth / 2.0 : 94.0), (float)(currentH / 2.0), 0.0f);

            StartSidebarCardComposition(v, c, gpuEase, 0.0f, new Vector3(0.96f, 0.96f, 1.0f), new Vector3(0.0f, -8.0f, 0.0f), 155, 185);
            StartAlertHeightStoryboard(wrapper, currentH, 0.0, 210, getSb, setSb, () =>
            {
                SetSidebarAlertImmediate(wrapper, card, false);
            });
        }
    }

    private static void StartSidebarCardComposition(
        Visual v,
        Compositor c,
        CompositionEasingFunction ease,
        float targetOpacity,
        Vector3 targetScale,
        Vector3 targetTranslation,
        double opacityMs,
        double transformMs)
    {
        ScalarKeyFrameAnimation op = c.CreateScalarKeyFrameAnimation();
        op.InsertKeyFrame(1.0f, targetOpacity, ease);
        op.Duration = TimeSpan.FromMilliseconds(opacityMs);

        Vector3KeyFrameAnimation sc = c.CreateVector3KeyFrameAnimation();
        sc.InsertKeyFrame(1.0f, targetScale, ease);
        sc.Duration = TimeSpan.FromMilliseconds(transformMs);

        Vector3KeyFrameAnimation tr = c.CreateVector3KeyFrameAnimation();
        tr.InsertKeyFrame(1.0f, targetTranslation, ease);
        tr.Duration = TimeSpan.FromMilliseconds(transformMs);

        v.StartAnimation("Opacity", op);
        v.StartAnimation("Scale", sc);
        v.StartAnimation("Translation", tr);
    }

    private static void StartAlertHeightStoryboard(
        Grid wrapper,
        double fromHeight,
        double toHeight,
        double durationMs,
        Func<Storyboard?> getSb,
        Action<Storyboard?> setSb,
        Action onCompleted)
    {
        void UpdateClip() =>
            wrapper.Clip = new RectangleGeometry
            {
                Rect = new Windows.Foundation.Rect(0.0, 0.0, 220.0, Math.Max(0.0, wrapper.ActualHeight))
            };

        UpdateClip();

        var heightAnim = new DoubleAnimation
        {
            From = fromHeight,
            To = toHeight,
            Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        var sb = new Storyboard();
        SizeChangedEventHandler? clipHandler = null;
        clipHandler = (_, _) =>
        {
            if (!ReferenceEquals(getSb(), sb))
            {
                wrapper.SizeChanged -= clipHandler;
                return;
            }
            UpdateClip();
        };
        wrapper.SizeChanged += clipHandler;

        Storyboard.SetTarget(heightAnim, wrapper);
        Storyboard.SetTargetProperty(heightAnim, "Height");
        sb.Children.Add(heightAnim);
        sb.Completed += (_, _) =>
        {
            wrapper.SizeChanged -= clipHandler;
            if (ReferenceEquals(getSb(), sb))
            {
                setSb(null);
                onCompleted();
            }
        };
        setSb(sb);
        sb.Begin();
    }
}
