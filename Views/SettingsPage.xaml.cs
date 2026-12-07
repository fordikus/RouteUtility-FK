using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ZapretFK.Services;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class SettingsPage : Page
{
    public MainViewModel ViewModel => App.MainViewModel;

    private readonly (Border Card, Border[] Rows)[] _groups;
    private string _lastAppliedQuery = string.Empty;
    private bool _isSuppressingHardwareToggle = true;

    public SettingsPage()
    {
        InitializeComponent();

        _groups =
        [
            (CardPersonalization, new[] { RowTheme, RowLang, RowHardwareAccel }),
            (CardNetwork, new[] { RowFlushDns, RowQuic, RowWinDivertCompat }),
            (CardLogsUpdates, new[] { RowLogs, RowAutoCheck, RowAutoInstall }),
            (CardAutostart, new[] { RowAutostartWinws, RowAutostartApp, RowStartMinimized, RowCloseToTray, RowAutostartProxy }),
            (CardTrayMenu, new[] { RowTrayStrategies, RowTrayGameFilter, RowTrayIpset, RowTrayOpen, RowTrayTools, RowTrayQuick })
        ];

        Loaded += (_, _) => OnPageActivated();
    }

    public void OnPageActivated()
    {
        _isSuppressingHardwareToggle = true;
        if (ToggleHardwareAcceleration != null &&
            ToggleHardwareAcceleration.IsOn != ViewModel.HardwareAcceleration)
        {
            ToggleHardwareAcceleration.IsOn = ViewModel.HardwareAcceleration;
        }
        _isSuppressingHardwareToggle = false;

        string current = (ViewModel.SettingsSearchQuery ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(current) && !string.Equals(current, _lastAppliedQuery, StringComparison.Ordinal))
        {
            ApplySearchFilter(current);
        }
        else if (string.IsNullOrEmpty(current) && !string.IsNullOrEmpty(_lastAppliedQuery))
        {
            ApplySearchFilter(string.Empty);
        }
    }

    private async void ToggleHardwareAcceleration_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSuppressingHardwareToggle || ToggleHardwareAcceleration == null)
        {
            return;
        }

        bool requested = ToggleHardwareAcceleration.IsOn;
        if (requested == ViewModel.HardwareAcceleration)
        {
            return;
        }

        if (requested)
        {
            ViewModel.HardwareAcceleration = true;
            return;
        }

        bool en = ViewModel.IsEnglish;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = en ? "Disable hardware acceleration?" : "Отключить аппаратное ускорение?",
            Content = en
                ? "Hardware acceleration uses your device GPU for smooth UI rendering, transitions, and scrolling.\n\nDisabling it simplifies animations and may reduce UI smoothness."
                : "Аппаратное ускорение использует GPU вашего устройства для плавной отрисовки интерфейса, переходов и прокрутки.\n\nЕсли отключить эту функцию, анимации будут упрощены, а интерфейс может работать менее плавно.",
            PrimaryButtonText = en ? "Disable anyway" : "Всё равно отключить",
            CloseButtonText = en ? "Keep enabled" : "Оставить включённым",
            DefaultButton = ContentDialogButton.Close
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            ViewModel.HardwareAcceleration = false;
        }
        else
        {
            _isSuppressingHardwareToggle = true;
            ToggleHardwareAcceleration.IsOn = true;
            _isSuppressingHardwareToggle = false;
        }
    }

    private void SettingsSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ApplySearchFilter(sender.Text);
    }

    private void BtnResetSearch_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SettingsSearchQuery = string.Empty;
        ApplySearchFilter(string.Empty);
    }

    private void ApplySearchFilter(string? query)
    {
        string trimmed = (query ?? string.Empty).Trim();
        _lastAppliedQuery = trimmed;
        string[] tokens = string.IsNullOrEmpty(trimmed)
            ? Array.Empty<string>()
            : trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool isFiltering = tokens.Length > 0;

        int totalVisible = 0;

        foreach ((Border card, Border[] rows) in _groups)
        {
            int visibleInCard = 0;
            foreach (Border row in rows)
            {
                bool matches = !isFiltering || (row.Tag is string tags &&
                    tokens.All(token => tags.Contains(token, StringComparison.OrdinalIgnoreCase)));

                row.Visibility = matches ? Visibility.Visible : Visibility.Collapsed;
                if (matches)
                {
                    visibleInCard++;
                    totalVisible++;
                }
            }

            card.Visibility = visibleInCard > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        Border[] autostartRows = [RowAutostartWinws, RowAutostartApp, RowStartMinimized, RowCloseToTray, RowAutostartProxy];
        for (int i = 0; i < autostartRows.Length; i++)
        {
            bool visible = autostartRows[i].Visibility == Visibility.Visible;
            AutostartRowsGrid.RowDefinitions[i + 1].Height = visible ? GridLength.Auto : new GridLength(0);
        }

        (Border Left, Border Right)[] trayRows =
        [
            (RowTrayStrategies, RowTrayGameFilter),
            (RowTrayIpset, RowTrayOpen),
            (RowTrayTools, RowTrayQuick)
        ];
        for (int r = 0; r < trayRows.Length; r++)
        {
            bool anyVisible = trayRows[r].Left.Visibility == Visibility.Visible || trayRows[r].Right.Visibility == Visibility.Visible;
            TrayTilesGrid.RowDefinitions[r].Height = anyVisible ? GridLength.Auto : new GridLength(0);
        }

        SettingsColumnsGrid.Visibility = totalVisible > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptySearchCard.Visibility = totalVisible == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (totalVisible == 0)
        {
            EmptySearchTitle.Text = ViewModel.L(
                $"По запросу «{trimmed}» ничего не найдено",
                $"No settings found for \"{trimmed}\"");
        }
    }
}
