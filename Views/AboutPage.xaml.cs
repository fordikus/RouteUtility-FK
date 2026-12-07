using System;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using ZapretFK.ViewModels;

namespace ZapretFK.Views;

public sealed partial class AboutPage : Page
{
    // Ссылка на GitHub-репозиторий / релизы Zapret FK CLI.
    private const string CliReleaseUrl = "https://github.com/fordikus/RouteUtility-FK-CLI";

    // Команда установки Zapret FK CLI для PowerShell (без прав администратора).
    private const string CliInstallPowerShellCommand =
        "irm https://raw.githubusercontent.com/fordikus/RouteUtility-FK-CLI/main/install.ps1 | iex";

    public MainViewModel ViewModel => App.MainViewModel;

    public AboutPage()
    {
        InitializeComponent();
    }

    private async void LinkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string url && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }

    private async void BtnDonate_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Поддержка автора Zapret FK",
            Content = "Спасибо за поддержку проекта! Вы можете поддержать автора через ссылки сообщества в Telegram или GitHub.",
            PrimaryButtonText = "Открыть Telegram",
            CloseButtonText = "Закрыть",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await Launcher.LaunchUriAsync(new Uri("https://t.me/fordikchannel"));
        }
    }

    private async void BtnTryCli_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Zapret FK CLI",
            Content = "Выберите способ получения облегчённой консольной версии (Zapret FK CLI):",
            PrimaryButtonText = "Через PowerShell",
            SecondaryButtonText = "Скачать с GitHub",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Primary
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            LaunchPowerShellInstallerNonElevated();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            if (!string.IsNullOrWhiteSpace(CliReleaseUrl) && Uri.TryCreate(CliReleaseUrl, UriKind.Absolute, out Uri? releaseUri))
            {
                await Launcher.LaunchUriAsync(releaseUri);
                return;
            }

            var noUrlDialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = "GitHub Zapret FK CLI",
                Content = "Ссылка на GitHub-репозиторий Zapret FK CLI скоро будет добавлена.",
                CloseButtonText = "Понятно"
            };
            await noUrlDialog.ShowAsync();
        }
    }

    private static void LaunchPowerShellInstallerNonElevated()
    {
        string cmd = CliInstallPowerShellCommand ?? string.Empty;
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(cmd));

        try
        {
            if (ZapretFK.Services.ProcessRunner.IsAdministrator())
            {
                Process.Start(new ProcessStartInfo(
                    "runas.exe",
                    $"/trustlevel:0x20000 \"cmd.exe /c start \\\"Zapret FK CLI\\\" powershell.exe -NoProfile -NoExit -EncodedCommand {encoded}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return;
            }
        }
        catch
        {
        }

        try
        {
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NoExit -EncodedCommand {encoded}")
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }
}
