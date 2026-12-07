using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class DnsPage : Page
{
    private DispatcherTimer? _pingTimer;
    private ElementTheme _lastAppliedTheme = ElementTheme.Default;

    public MainViewModel ViewModel => App.MainViewModel;

    public DnsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => DispatcherQueue?.TryEnqueue(RefreshThemePingBadges);
    }

    public void OnPageActivated()
    {
        if (_lastAppliedTheme != ActualTheme)
        {
            RefreshThemePingBadges();
        }
        _ = ViewModel.RefreshDnsStatusAndPingAsync(refreshAdapterInfo: true);
        EnsureTimer();
    }

    private void RefreshThemePingBadges()
    {
        _lastAppliedTheme = ActualTheme;
        foreach (DnsPresetItem preset in ViewModel.DnsPresets)
        {
            preset.NotifyPingThemeRefresh();
        }
    }

    public void OnPageDeactivated()
    {
        _pingTimer?.Stop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        OnPageActivated();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _pingTimer?.Stop();
    }

    private void EnsureTimer()
    {
        if (_pingTimer == null)
        {
            _pingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _pingTimer.Tick += (_, _) =>
            {
                if (Visibility == Visibility.Visible)
                {
                    _ = ViewModel.RefreshDnsPingOnlyAsync();
                }
            };
        }

        if (!_pingTimer.IsEnabled)
        {
            _pingTimer.Start();
        }
    }
}
