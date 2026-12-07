using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class TgProxyPage : Page
{
    private DispatcherTimer? _statsTimer;

    public MainViewModel ViewModel => App.MainViewModel;

    public TgProxyPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnPageActivated()
    {
        ViewModel.RefreshTgProxyStats();
        StartStatsTimer();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        OnPageActivated();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _statsTimer?.Stop();
    }

    private void StartStatsTimer()
    {
        if (_statsTimer == null)
        {
            _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _statsTimer.Tick += (_, _) =>
            {
                if (Visibility == Visibility.Visible)
                {
                    ViewModel.RefreshTgProxyStats();
                }
            };
        }
        if (!_statsTimer.IsEnabled)
        {
            _statsTimer.Start();
        }
    }

    private async void BtnOpenTelegram_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Uri.TryCreate(ViewModel.TgProxyLink, UriKind.Absolute, out Uri? uri))
            {
                await Launcher.LaunchUriAsync(uri);
            }
        }
        catch
        {
        }
    }

    private async void BtnProxySettings_Click(object sender, RoutedEventArgs e)
    {
        var list = new StackPanel { Spacing = 8 };

        void RebuildRows()
        {
            list.Children.Clear();
            list.Children.Add(BuildToggleRow("Запускать прокси вместе с приложением", ViewModel.TgAutoStart, v => ViewModel.TgAutoStart = v));
            list.Children.Add(BuildToggleRow("CF-прокси fallback", ViewModel.TgCfProxyFallback, v => ViewModel.TgCfProxyFallback = v));
            list.Children.Add(BuildNumberRow("Порт прослушивания (применится после перезапуска)", ViewModel.TgPort, 1, 65535, v => ViewModel.TgPort = (int)v));
            list.Children.Add(BuildTextRow("Адрес прослушивания", ViewModel.TgHost, "127.0.0.1", v => ViewModel.TgHost = v));
            list.Children.Add(BuildTextRow("IP дата-центров Telegram", ViewModel.TgDcIps, "2:149.154.167.220...", v => ViewModel.TgDcIps = v));
            list.Children.Add(BuildNumberRow("Размер пула WebSocket", ViewModel.TgPoolSize, 0, 32, v => ViewModel.TgPoolSize = (int)v));
            list.Children.Add(BuildNumberRow("Буфер сокета (КБ)", ViewModel.TgBufferKb, 4, 4096, v => ViewModel.TgBufferKb = (int)v));
            list.Children.Add(BuildTextRow("Свои CF-домены", ViewModel.TgCfDomains, "example.com, example.org", v => ViewModel.TgCfDomains = v));
            list.Children.Add(BuildTextRow("CF Worker-домены", ViewModel.TgWorkerDomains, "worker.example.workers.dev", v => ViewModel.TgWorkerDomains = v));
            list.Children.Add(BuildTextRow("FakeTLS-домен", ViewModel.TgFakeTlsDomain, "example.com", v => ViewModel.TgFakeTlsDomain = v));
            list.Children.Add(BuildToggleRow("Только тестовые DC", ViewModel.TgForceTestDc, v => ViewModel.TgForceTestDc = v));
            list.Children.Add(BuildToggleRow("PROXY-протокол", ViewModel.TgProxyProtocol, v => ViewModel.TgProxyProtocol = v));
            list.Children.Add(BuildToggleRow("Отключить TLS для CF (порт 80)", ViewModel.TgNoSecure, v => ViewModel.TgNoSecure = v));
            list.Children.Add(BuildToggleRow("Без прямых подключений к DC (только CF)", ViewModel.TgNoDirect, v => ViewModel.TgNoDirect = v));
        }

        RebuildRows();

        var resetBtn = new Button { Content = "Сбросить параметры по умолчанию", HorizontalAlignment = HorizontalAlignment.Left };
        resetBtn.Click += (_, _) =>
        {
            ViewModel.ResetTgSettingsCommand.Execute(null);
            RebuildRows();
        };

        var root = new StackPanel { Spacing = 12, Width = 494 };
        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 380,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 14, 0),
            Content = list
        });
        root.Children.Add(resetBtn);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Параметры Telegram Proxy",
            Content = root,
            CloseButtonText = "Готово",
            DefaultButton = ContentDialogButton.Close
        };

        await dialog.ShowAsync();
        await ViewModel.ApplyTgSettingsIfRunningAsync();
    }

    private Border BuildToggleRow(string label, bool initial, Action<bool> onChanged)
    {
        var toggle = new ToggleSwitch { IsOn = initial, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += (_, _) => onChanged(toggle.IsOn);
        return WrapSettingRow(label, toggle);
    }

    private Border BuildNumberRow(string label, int initial, double min, double max, Action<double> onChanged)
    {
        var box = new NumberBox
        {
            Value = initial,
            Minimum = min,
            Maximum = max,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Width = 124
        };
        box.ValueChanged += (_, args) =>
        {
            if (!double.IsNaN(args.NewValue))
            {
                onChanged(args.NewValue);
            }
        };
        return WrapSettingRow(label, box);
    }

    private Border BuildTextRow(string label, string initial, string placeholder, Action<string> onChanged)
    {
        var box = new TextBox
        {
            Text = initial ?? string.Empty,
            PlaceholderText = placeholder,
            Width = 180,
            FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["AppMonospaceFont"]
        };
        box.TextChanged += (_, _) => onChanged(box.Text);
        return WrapSettingRow(label, box);
    }

    private Border WrapSettingRow(string label, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };

        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 0);
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);

        return new Border
        {
            Style = (Style)Application.Current.Resources["FluentNestedTileStyle"],
            Padding = new Thickness(12, 8, 12, 8),
            Child = grid
        };
    }
}
