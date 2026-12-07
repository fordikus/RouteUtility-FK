using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using ZapretFK.Services;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class DiagnosticsPage : Page
{
    private readonly Dictionary<DiagnosticServiceItem, (Border Pill, TextBlock PillText, TextBlock LatencyText, Grid IconHost, TextBlock DomainText)> _cardRefs = new();
    private readonly Dictionary<DiagnosticServiceItem, FrameworkElement> _cardElements = new();
    private readonly HashSet<DiagnosticServiceItem> _seenItems = new();
    private readonly HashSet<DiagnosticServiceItem> _deletingItems = new();
    private Dictionary<DiagnosticServiceItem, Vector2>? _pendingReflowPositions;
    private DispatcherTimer? _diagTimer;
    private bool _eventsAttached;
    private bool _initialBuilt;
    private bool _smoothScrollAttached;
    private ElementTheme _lastAppliedTheme = ElementTheme.Default;

    public MainViewModel ViewModel => App.MainViewModel;

    public DiagnosticsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => DispatcherQueue?.TryEnqueue(RefreshThemeBrushes);
    }

    public void OnPageActivated()
    {
        _ = ViewModel.CheckAllDiagnosticsAsync(includeEnvironmentChecks: true);
        EnsureTimer();
    }

    public void OnPageDeactivated()
    {
        _diagTimer?.Stop();
    }

    private void EnsureTimer()
    {
        if (_diagTimer == null)
        {
            _diagTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            _diagTimer.Tick += (_, _) =>
            {
                if (Visibility == Visibility.Visible && App.IsMainWindowVisibleAndRestored())
                {
                    _ = ViewModel.CheckAllDiagnosticsAsync(includeEnvironmentChecks: false);
                }
            };
        }
        if (!_diagTimer.IsEnabled)
        {
            _diagTimer.Start();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_smoothScrollAttached)
        {
            _smoothScrollAttached = true;
            SmoothScrollHelper.AttachDescendant(this, pixelsPerNotch: 72.0);
        }

        AttachServiceEvents();
        if (ServicesGrid.Children.Count == 0 || ServicesGrid.Children.Count != ViewModel.DiagnosticServices.Count)
        {
            RebuildServiceCards();
        }
        else if (_lastAppliedTheme != ActualTheme)
        {
            RefreshThemeBrushes();
        }
        _lastAppliedTheme = ActualTheme;

        OnPageActivated();
    }

    private void RefreshThemeBrushes()
    {
        _lastAppliedTheme = ActualTheme;
        Brush secondary = App.GetThemeBrush("TextFillColorSecondaryBrush");
        foreach ((DiagnosticServiceItem item, var refs) in _cardRefs)
        {
            refs.DomainText.Foreground = secondary;
            UpdateCardVisualState(item, refs.Pill, refs.PillText, refs.LatencyText);

            if (refs.IconHost.Children.Count > 0 &&
                refs.IconHost.Children[0] is Border fallback &&
                Equals(fallback.Tag, "FallbackGlobe"))
            {
                fallback.Background = App.GetThemeBrush("FluentCardBackgroundBrush");
                fallback.BorderBrush = App.GetThemeBrush("FluentCardBorderBrush");
            }
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _diagTimer?.Stop();
        DetachServiceEvents();
    }

    private void AttachServiceEvents()
    {
        if (_eventsAttached)
        {
            return;
        }
        _eventsAttached = true;
        ViewModel.DiagnosticServices.CollectionChanged += DiagnosticServices_CollectionChanged;
        foreach (DiagnosticServiceItem item in ViewModel.DiagnosticServices)
        {
            item.PropertyChanged += ServiceItem_PropertyChanged;
        }
    }

    private void DetachServiceEvents()
    {
        if (!_eventsAttached)
        {
            return;
        }
        _eventsAttached = false;
        ViewModel.DiagnosticServices.CollectionChanged -= DiagnosticServices_CollectionChanged;
        foreach (DiagnosticServiceItem item in ViewModel.DiagnosticServices)
        {
            item.PropertyChanged -= ServiceItem_PropertyChanged;
        }
    }

    private void DiagnosticServices_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (DiagnosticServiceItem item in e.OldItems)
            {
                item.PropertyChanged -= ServiceItem_PropertyChanged;
                _seenItems.Remove(item);
                _deletingItems.Remove(item);
            }
        }
        if (e.NewItems != null)
        {
            foreach (DiagnosticServiceItem item in e.NewItems)
            {
                item.PropertyChanged += ServiceItem_PropertyChanged;
            }
        }
        RebuildServiceCards();
    }

    private void ServiceItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is DiagnosticServiceItem item && _cardRefs.TryGetValue(item, out var refs))
        {
            if (e.PropertyName == nameof(DiagnosticServiceItem.IconPath) ||
                e.PropertyName == nameof(DiagnosticServiceItem.VectorType))
            {
                refs.IconHost.Children.Clear();
                refs.IconHost.Children.Add(CreateServiceIcon(item));
                return;
            }
            UpdateCardVisualState(item, refs.Pill, refs.PillText, refs.LatencyText);
        }
        else
        {
            RebuildServiceCards();
        }
    }

    private void RebuildServiceCards()
    {
        if (ServicesGrid == null)
        {
            return;
        }

        Dictionary<DiagnosticServiceItem, Vector2>? previousPositions = _pendingReflowPositions;
        _pendingReflowPositions = null;

        _cardRefs.Clear();
        _cardElements.Clear();
        ServicesGrid.Children.Clear();
        ServicesGrid.RowDefinitions.Clear();

        int count = ViewModel.DiagnosticServices.Count;
        int rows = (count + 1) / 2;
        for (int r = 0; r < rows; r++)
        {
            ServicesGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var reflowCards = new List<(FrameworkElement Card, Vector2 OldPos)>();
        for (int i = 0; i < count; i++)
        {
            DiagnosticServiceItem item = ViewModel.DiagnosticServices[i];
            FrameworkElement card = BuildServiceCard(item);
            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            ServicesGrid.Children.Add(card);
            _cardElements[item] = card;

            bool isNew = _seenItems.Add(item);
            if (_initialBuilt && isNew)
            {
                AnimateCardEntrance(card);
            }
            else if (previousPositions != null && previousPositions.TryGetValue(item, out Vector2 oldPos))
            {
                reflowCards.Add((card, oldPos));
            }
        }

        if (reflowCards.Count > 0)
        {
            ServicesGrid.DispatcherQueue.TryEnqueue(() =>
            {
                foreach ((FrameworkElement card, Vector2 oldPos) in reflowCards)
                {
                    if (!card.IsLoaded || ServicesGrid == null)
                    {
                        continue;
                    }

                    GeneralTransform t = card.TransformToVisual(ServicesGrid);
                    Windows.Foundation.Point newPt = t.TransformPoint(new Windows.Foundation.Point(0, 0));
                    float dx = oldPos.X - (float)newPt.X;
                    float dy = oldPos.Y - (float)newPt.Y;
                    if (MathF.Abs(dx) < 1.0f && MathF.Abs(dy) < 1.0f)
                    {
                        continue;
                    }

                    ElementCompositionPreview.SetIsTranslationEnabled(card, true);
                    Visual v = ElementCompositionPreview.GetElementVisual(card);
                    Compositor c = v.Compositor;
                    CompositionEasingFunction ease = c.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));

                    Vector3KeyFrameAnimation slide = c.CreateVector3KeyFrameAnimation();
                    slide.InsertKeyFrame(0.0f, new Vector3(dx, dy, 0.0f));
                    slide.InsertKeyFrame(1.0f, Vector3.Zero, ease);
                    slide.Duration = TimeSpan.FromMilliseconds(220);
                    v.StartAnimation("Translation", slide);
                }
            });
        }

        _initialBuilt = true;
    }

    private void AnimateCardDelete(DiagnosticServiceItem item, FrameworkElement cardButton)
    {
        if (!_deletingItems.Add(item))
        {
            return;
        }

        cardButton.IsHitTestVisible = false;
        ElementCompositionPreview.SetIsTranslationEnabled(cardButton, true);
        Visual visual = ElementCompositionPreview.GetElementVisual(cardButton);
        Compositor compositor = visual.Compositor;
        visual.CenterPoint = new Vector3((float)cardButton.ActualWidth / 2.0f, (float)cardButton.ActualHeight / 2.0f, 0.0f);

        CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.40f, 0.00f),
            new Vector2(1.00f, 1.00f));

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        ScalarKeyFrameAnimation op = compositor.CreateScalarKeyFrameAnimation();
        op.InsertKeyFrame(0.0f, 1.0f);
        op.InsertKeyFrame(1.0f, 0.0f, ease);
        op.Duration = TimeSpan.FromMilliseconds(160);

        Vector3KeyFrameAnimation sc = compositor.CreateVector3KeyFrameAnimation();
        sc.InsertKeyFrame(0.0f, Vector3.One);
        sc.InsertKeyFrame(1.0f, new Vector3(0.92f, 0.92f, 1.0f), ease);
        sc.Duration = TimeSpan.FromMilliseconds(175);

        Vector3KeyFrameAnimation tr = compositor.CreateVector3KeyFrameAnimation();
        tr.InsertKeyFrame(0.0f, Vector3.Zero);
        tr.InsertKeyFrame(1.0f, new Vector3(0.0f, -8.0f, 0.0f), ease);
        tr.Duration = TimeSpan.FromMilliseconds(175);

        visual.StartAnimation("Opacity", op);
        visual.StartAnimation("Scale", sc);
        visual.StartAnimation("Translation", tr);
        batch.End();

        batch.Completed += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ServicesGrid != null)
                {
                    var snapshot = new Dictionary<DiagnosticServiceItem, Vector2>();
                    foreach ((DiagnosticServiceItem svc, FrameworkElement el) in _cardElements)
                    {
                        if (!ReferenceEquals(svc, item) && el.IsLoaded)
                        {
                            GeneralTransform transform = el.TransformToVisual(ServicesGrid);
                            Windows.Foundation.Point pt = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
                            snapshot[svc] = new Vector2((float)pt.X, (float)pt.Y);
                        }
                    }
                    _pendingReflowPositions = snapshot;
                }

                ViewModel.RemoveDiagnosticSiteCommand.Execute(item);
            });
        };
    }

    private static void AnimateCardEntrance(FrameworkElement card)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(card, true);
        Visual visual = ElementCompositionPreview.GetElementVisual(card);
        Compositor compositor = visual.Compositor;

        visual.Opacity = 0.0f;
        visual.Properties.InsertVector3("Translation", new Vector3(0.0f, 14.0f, 0.0f));
        visual.Scale = new Vector3(0.96f, 0.96f, 1.0f);

        void Run()
        {
            visual.CenterPoint = new Vector3((float)card.ActualWidth / 2.0f, (float)card.ActualHeight / 2.0f, 0.0f);
            CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(
                new Vector2(0.16f, 1.00f),
                new Vector2(0.30f, 1.00f));

            ScalarKeyFrameAnimation op = compositor.CreateScalarKeyFrameAnimation();
            op.InsertKeyFrame(0.0f, 0.0f);
            op.InsertKeyFrame(1.0f, 1.0f, ease);
            op.Duration = TimeSpan.FromMilliseconds(220);

            Vector3KeyFrameAnimation tr = compositor.CreateVector3KeyFrameAnimation();
            tr.InsertKeyFrame(0.0f, new Vector3(0.0f, 14.0f, 0.0f));
            tr.InsertKeyFrame(1.0f, Vector3.Zero, ease);
            tr.Duration = TimeSpan.FromMilliseconds(250);

            Vector3KeyFrameAnimation sc = compositor.CreateVector3KeyFrameAnimation();
            sc.InsertKeyFrame(0.0f, new Vector3(0.96f, 0.96f, 1.0f));
            sc.InsertKeyFrame(1.0f, Vector3.One, ease);
            sc.Duration = TimeSpan.FromMilliseconds(250);

            visual.StartAnimation("Opacity", op);
            visual.StartAnimation("Translation", tr);
            visual.StartAnimation("Scale", sc);
        }

        card.DispatcherQueue.TryEnqueue(Run);
    }

    private FrameworkElement BuildServiceCard(DiagnosticServiceItem item)
    {
        var cardButton = new Button
        {
            Style = Application.Current.Resources["DiagnosticCardButtonStyle"] as Style,
            Tag = item
        };
        ToolTipService.SetToolTip(cardButton, ViewModel.L("Нажмите для мгновенной проверки", "Click for instant check"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cardButton, item.Name);
        cardButton.Click += (_, _) => ViewModel.CheckServiceCommand.Execute(item);

        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Row 0: Icon + Title/Domain + Status Pill
        var topRow = new Grid { ColumnSpacing = 12 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconHost = new Grid
        {
            Width = 28,
            Height = 28,
            VerticalAlignment = VerticalAlignment.Center
        };
        iconHost.Children.Add(CreateServiceIcon(item));
        Grid.SetColumn(iconHost, 0);
        topRow.Children.Add(iconHost);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        titleStack.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold
        });
        var domainTxt = new TextBlock
        {
            Text = item.Domain,
            FontSize = 11.5,
            Foreground = App.GetThemeBrush("TextFillColorSecondaryBrush")
        };
        titleStack.Children.Add(domainTxt);
        Grid.SetColumn(titleStack, 1);
        topRow.Children.Add(titleStack);

        var pillText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold
        };
        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 3, 10, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = pillText
        };
        Grid.SetColumn(statusPill, 2);
        topRow.Children.Add(statusPill);

        Grid.SetRow(topRow, 0);
        root.Children.Add(topRow);

        // Row 1: Latency + Optional Remove "x" Button for Custom Sites
        var bottomRow = new Grid();
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var latencyTxt = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        UpdateCardVisualState(item, statusPill, pillText, latencyTxt);
        _cardRefs[item] = (statusPill, pillText, latencyTxt, iconHost, domainTxt);
        Grid.SetColumn(latencyTxt, 0);
        bottomRow.Children.Add(latencyTxt);

        if (item.IsCustom)
        {
            var removeBtn = new Button
            {
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                Content = new FontIcon
                {
                    Glyph = "\uE711",
                    FontFamily = new FontFamily("Segoe Fluent Icons"),
                    FontSize = 9
                }
            };
            ToolTipService.SetToolTip(removeBtn, ViewModel.L("Удалить сайт", "Remove site"));
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(removeBtn, ViewModel.L("Удалить сайт", "Remove site"));
            removeBtn.Click += (_, _) => AnimateCardDelete(item, cardButton);
            Grid.SetColumn(removeBtn, 1);
            bottomRow.Children.Add(removeBtn);
        }

        Grid.SetRow(bottomRow, 1);
        root.Children.Add(bottomRow);

        cardButton.Content = root;
        return cardButton;
    }

    private static void UpdateCardVisualState(DiagnosticServiceItem item, Border statusPill, TextBlock pillText, TextBlock latencyTxt)
    {
        statusPill.Background = App.GetThemeBrush(item.IsReachable ? "StatusBadgeSuccessBgBrush" : "StatusBadgeCriticalBgBrush");
        statusPill.BorderBrush = App.GetThemeBrush(item.IsReachable ? "StatusBadgeSuccessBorderBrush" : "StatusBadgeCriticalBorderBrush");
        pillText.Text = item.StatusText;
        pillText.Foreground = App.GetThemeBrush(item.IsReachable ? "StatusBadgeSuccessFgBrush" : "StatusBadgeCriticalFgBrush");

        Brush latencyBrush;
        if (!item.IsReachable)
        {
            latencyBrush = App.GetThemeBrush("StatusBadgeCriticalFgBrush");
        }
        else if (item.LatencyMs >= 0 && item.LatencyMs < 110)
        {
            latencyBrush = App.GetThemeBrush("StatusBadgeSuccessFgBrush");
        }
        else if (item.LatencyMs <= 280)
        {
            latencyBrush = App.GetThemeBrush("AccentBlueBrush");
        }
        else
        {
            latencyBrush = App.GetThemeBrush("StatusBadgeCautionFgBrush");
        }

        latencyTxt.Text = item.LatencyText;
        latencyTxt.Foreground = latencyBrush;
    }

    private static FrameworkElement CreateServiceIcon(DiagnosticServiceItem item)
    {
        if (item.VectorType == "YouTube")
        {
            var vb = (Viewbox)XamlReader.Load(
                "<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='28' Height='28'>" +
                "<Canvas Width='24' Height='24'>" +
                "<Path Data='M23.498,6.186 C23.222,5.154 22.411,4.343 21.379,4.067 C19.505,3.565 12,3.565 12,3.565 C12,3.565 4.495,3.565 2.621,4.067 C1.589,4.343 0.778,5.154 0.502,6.186 C0,8.06 0,12 0,12 C0,12 0,15.94 0.502,17.814 C0.778,18.846 1.589,19.657 2.621,19.933 C4.495,20.435 12,20.435 12,20.435 C12,20.435 19.505,20.435 21.379,19.933 C22.411,19.657 23.222,18.846 23.498,17.814 C24,15.94 24,12 24,12 C24,12 24,8.06 23.498,6.186 Z' Fill='#FF0000' />" +
                "<Polygon Points='9.545,15.568 15.818,12 9.545,8.432' Fill='#FFFFFF' />" +
                "</Canvas></Viewbox>");
            vb.VerticalAlignment = VerticalAlignment.Center;
            return vb;
        }

        if (item.VectorType == "Discord")
        {
            var vb = (Viewbox)XamlReader.Load(
                "<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='26' Height='26'>" +
                "<Canvas Width='24' Height='24'>" +
                "<Rectangle Width='24' Height='24' RadiusX='6' RadiusY='6' Fill='#5865F2' />" +
                "<Path Data='M19.27,5.33 C17.94,4.71 16.5,4.26 15,4 c-0.06,0 -0.09,0.01 -0.07,0.03 c-0.18,0.33 -0.39,0.76 -0.53,1.09 a16.09,16.09 0 0 0 -4.8,0 c-0.14,-0.34 -0.35,-0.76 -0.54,-1.09 c-0.01,-0.02 -0.04,-0.03 -0.07,-0.03 c-1.5,0.26 -2.93,0.71 -4.27,1.33 c-0.01,0 -0.02,0.01 -0.03,0.02 c-2.72,4.07 -3.47,8.03 -3.1,11.95 c0,0.02 0.01,0.04 0.03,0.05 c1.8,1.32 3.53,2.12 5.24,2.65 c0.03,0.01 0.06,0 0.07,-0.02 c0.4,-0.55 0.76,-1.13 1.07,-1.74 c0.02,-0.04 0,-0.08 -0.04,-0.09 c-0.57,-0.22 -1.11,-0.48 -1.64,-0.78 c-0.04,-0.02 -0.04,-0.08 -0.01,-0.11 c0.11,-0.08 0.22,-0.17 0.33,-0.25 c0.02,-0.02 0.05,-0.02 0.07,-0.01 c3.44,1.57 7.15,1.57 10.55,0 c0.02,-0.01 0.05,-0.01 0.07,0.01 c0.11,0.09 0.22,0.17 0.33,0.26 c0.04,0.03 0.04,0.09 -0.01,0.11 c-0.52,0.31 -1.07,0.56 -1.64,0.78 c-0.04,0.01 -0.05,0.06 -0.04,0.09 c0.32,0.61 0.68,1.19 1.07,1.74 c0.03,0.01 0.06,0.02 0.09,0.01 c1.72,-0.53 3.45,-1.33 5.25,-2.65 c0.02,-0.01 0.03,-0.03 0.03,-0.05 c0.44,-4.53 -0.73,-8.46 -3.1,-11.95 c-0.01,-0.01 -0.02,-0.02 -0.04,-0.02 z M8.52,14.91 c-1.03,0 -1.89,-0.95 -1.89,-2.12 s0.84,-2.12 1.89,-2.12 c1.06,0 1.9,0.96 1.89,2.12 c0,1.17 -0.84,2.12 -1.89,2.12 z m6.97,0 c-1.03,0 -1.89,-0.95 -1.89,-2.12 s0.84,-2.12 1.89,-2.12 c1.06,0 1.9,0.96 1.89,2.12 c0,1.17 -0.83,2.12 -1.89,2.12 z' Fill='#FFFFFF' />" +
                "</Canvas></Viewbox>");
            vb.VerticalAlignment = VerticalAlignment.Center;
            return vb;
        }

        if (item.VectorType == "Twitch")
        {
            var vb = (Viewbox)XamlReader.Load(
                "<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='26' Height='26'>" +
                "<Canvas Width='21' Height='24'>" +
                "<Polygon Points='5.3,1.9 18.7,1.9 18.7,11.0 15.3,14.4 12.0,14.4 9.1,17.2 9.1,14.4 5.3,14.4' Fill='#FFFFFF' />" +
                "<Path Data='M4.286,0 L0,4.286 V19.714 H5.143 V24 L9.429,19.714 H12.857 L20.571,12 V0 H4.286 Z M18.857,11.143 L15.429,14.571 H12 L9,17.571 V14.571 H5.143 V1.714 H18.857 V11.143 Z' Fill='#9146FF' />" +
                "<Rectangle Canvas.Left='14.57' Canvas.Top='5.57' Width='1.71' Height='5.14' Fill='#9146FF' />" +
                "<Rectangle Canvas.Left='9.86' Canvas.Top='5.57' Width='1.71' Height='5.14' Fill='#9146FF' />" +
                "</Canvas></Viewbox>");
            vb.VerticalAlignment = VerticalAlignment.Center;
            return vb;
        }

        if (item.VectorType == "Cloudflare")
        {
            var vb = (Viewbox)XamlReader.Load(
                "<Viewbox xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='28' Height='13'>" +
                "<Canvas Width='256' Height='117'>" +
                "<Path Data='M205.5,50.8 C204.7,50.8 203.8,50.8 203,50.9 C202.9,50.9 202.7,50.9 202.6,51 C202.1,51.2 201.8,51.5 201.6,52 L198,64.7 C196.4,70.1 197,75.2 199.6,78.8 C202,82.2 206,84.2 210.9,84.5 L230.6,85.7 C231.2,85.7 231.7,86 232,86.5 C232.3,87 232.4,87.6 232.2,88.2 C231.9,89.1 231,89.8 230.1,89.9 L209.6,91.1 C198.5,91.6 186.5,100.7 182.3,111.7 L180.8,115.6 C180.7,115.9 180.7,116.3 180.9,116.6 C181.1,116.9 181.4,117.1 181.8,117.1 L252.2,117.1 C253,117.1 253.8,116.5 254,115.7 C255.3,111.2 255.9,106.6 255.9,101.9 C255.9,73.7 233.3,50.9 205.4,50.9' Fill='#FBAD41' />" +
                "<Path Data='M174.8,115.4 L176.1,110.8 C177.7,105.4 177.1,100.3 174.5,96.7 C172.1,93.3 168.1,91.3 163.2,91 L70.8,89.8 C70.2,89.8 69.7,89.5 69.3,89 C69,88.5 68.9,87.9 69.1,87.3 C69.4,86.4 70.3,85.7 71.3,85.7 L164.5,84.5 C175.6,84 187.5,74.9 191.7,63.9 L197,49.9 C197.2,49.3 197.3,48.7 197.2,48 C191.1,20.5 166.9,0 138,0 C111.3,0 88.7,17.4 80.5,41.6 C75,37.4 68.2,35.5 61.3,36.2 C48.5,37.5 38.2,47.9 36.9,60.8 C36.6,64 36.8,67.3 37.6,70.4 C16.8,71.1 0,88.5 0,109.7 C0,111.6 0.1,113.5 0.4,115.4 C0.5,116.3 1.3,117 2.2,117 L172.7,117 C173.7,117 174.5,116.3 174.8,115.4' Fill='#F6821F' />" +
                "</Canvas></Viewbox>");
            vb.VerticalAlignment = VerticalAlignment.Center;
            return vb;
        }

        if (!string.IsNullOrEmpty(item.IconPath))
        {
            if (item.IconPath.StartsWith("ms-appx:", StringComparison.OrdinalIgnoreCase))
            {
                return new Image
                {
                    Source = new BitmapImage(new Uri(item.IconPath)),
                    Width = 24,
                    Height = 24,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            var bmp = new BitmapImage(new Uri(item.IconPath))
            {
                DecodePixelWidth = 56,
                DecodePixelHeight = 56
            };
            var img = new Image
            {
                Source = bmp,
                Width = 28,
                Height = 28,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var iconBorder = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center,
                Child = img
            };
            Visual borderVis = ElementCompositionPreview.GetElementVisual(iconBorder);
            Compositor compositor = borderVis.Compositor;
            CompositionRoundedRectangleGeometry clipGeom = compositor.CreateRoundedRectangleGeometry();
            clipGeom.Size = new Vector2(28.0f, 28.0f);
            clipGeom.CornerRadius = new Vector2(6.0f, 6.0f);
            borderVis.Clip = compositor.CreateGeometricClip(clipGeom);

            bmp.ImageOpened += (_, _) =>
            {
                if (bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
                {
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(img, $"SiteIcon:{item.Domain}");
                }
            };
            bmp.ImageFailed += (_, _) =>
            {
                if (iconBorder.Parent is Grid host)
                {
                    host.Children.Clear();
                    host.Children.Add(CreateFallbackGlobeIcon());
                }
            };
            return iconBorder;
        }

        return CreateFallbackGlobeIcon();
    }

    private static Border CreateFallbackGlobeIcon() => new()
    {
        Tag = "FallbackGlobe",
        Width = 28,
        Height = 28,
        CornerRadius = new CornerRadius(6),
        Background = App.GetThemeBrush("FluentCardBackgroundBrush"),
        BorderBrush = App.GetThemeBrush("FluentCardBorderBrush"),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new FontIcon
        {
            Glyph = "\uE774",
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = 15
        }
    };

    private void QuickPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is QuickPresetSiteItem preset)
        {
            ViewModel.AddQuickPresetCommand.Execute(preset);
        }
    }

    private void CustomSiteBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ViewModel.AddCustomSiteCommand.Execute(null);
        }
    }
}
