using System;
using System.ComponentModel;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class UpdatesPage : Page
{
    private Border? _loaderTrack;
    private Border? _longBar;
    private Border? _shortBar;

    public MainViewModel ViewModel => App.MainViewModel;

    public UpdatesPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnPageActivated()
    {
        SyncLoaderAnimation();
    }

    public void OnPageDeactivated()
    {
        StopLoaderAnimation();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        SyncLoaderAnimation();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        StopLoaderAnimation();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsAnyUpdateChecking))
        {
            DispatcherQueue.TryEnqueue(SyncLoaderAnimation);
        }
    }

    private void CheckLoaderTrack_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Border track && track.Child is Grid grid && grid.Children.Count >= 2)
        {
            _loaderTrack = track;
            _longBar = grid.Children[0] as Border;
            _shortBar = grid.Children[1] as Border;

            Visual trackVisual = ElementCompositionPreview.GetElementVisual(track);
            trackVisual.Clip ??= trackVisual.Compositor.CreateInsetClip(0.0f, 0.0f, 0.0f, 0.0f);
            SyncLoaderAnimation();
        }
    }

    private void SyncLoaderAnimation()
    {
        if (_loaderTrack == null || _longBar == null || _shortBar == null)
        {
            return;
        }

        if (!ViewModel.IsAnyUpdateChecking)
        {
            StopLoaderAnimation();
            return;
        }

        float trackWidth = (float)_loaderTrack.ActualWidth;
        if (trackWidth <= 0.0f)
        {
            return;
        }

        float longWidth = Math.Clamp(trackWidth * 0.44f, 150.0f, 220.0f);
        float shortWidth = Math.Clamp(trackWidth * 0.24f, 80.0f, 120.0f);
        _longBar.Width = longWidth;
        _shortBar.Width = shortWidth;

        ElementCompositionPreview.SetIsTranslationEnabled(_longBar, true);
        ElementCompositionPreview.SetIsTranslationEnabled(_shortBar, true);

        Visual longVisual = ElementCompositionPreview.GetElementVisual(_longBar);
        Visual shortVisual = ElementCompositionPreview.GetElementVisual(_shortBar);
        Compositor compositor = longVisual.Compositor;

        longVisual.StopAnimation("Translation");
        shortVisual.StopAnimation("Translation");

        CompositionEasingFunction win11Ease = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.40f, 0.00f),
            new Vector2(0.60f, 1.00f));

        TimeSpan cycle = TimeSpan.FromMilliseconds(1850);

        // Authentic Windows 11 continuous left-to-right sweep with transparent track
        Vector3KeyFrameAnimation longAnim = compositor.CreateVector3KeyFrameAnimation();
        longAnim.InsertKeyFrame(0.00f, new Vector3(-longWidth, 0.0f, 0.0f));
        longAnim.InsertKeyFrame(0.68f, new Vector3(trackWidth + 16.0f, 0.0f, 0.0f), win11Ease);
        longAnim.InsertKeyFrame(1.00f, new Vector3(trackWidth + 16.0f, 0.0f, 0.0f));
        longAnim.Duration = cycle;
        longAnim.IterationBehavior = AnimationIterationBehavior.Forever;

        Vector3KeyFrameAnimation shortAnim = compositor.CreateVector3KeyFrameAnimation();
        shortAnim.InsertKeyFrame(0.00f, new Vector3(-shortWidth - 16.0f, 0.0f, 0.0f));
        shortAnim.InsertKeyFrame(0.36f, new Vector3(-shortWidth - 16.0f, 0.0f, 0.0f));
        shortAnim.InsertKeyFrame(0.96f, new Vector3(trackWidth + 16.0f, 0.0f, 0.0f), win11Ease);
        shortAnim.InsertKeyFrame(1.00f, new Vector3(trackWidth + 16.0f, 0.0f, 0.0f));
        shortAnim.Duration = cycle;
        shortAnim.IterationBehavior = AnimationIterationBehavior.Forever;

        longVisual.StartAnimation("Translation", longAnim);
        shortVisual.StartAnimation("Translation", shortAnim);
    }

    private void StopLoaderAnimation()
    {
        if (_longBar != null)
        {
            ElementCompositionPreview.GetElementVisual(_longBar).StopAnimation("Translation");
        }
        if (_shortBar != null)
        {
            ElementCompositionPreview.GetElementVisual(_shortBar).StopAnimation("Translation");
        }
    }
}
