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

    private const string DonateUrl = "https://www.donationalerts.com/r/fordik130";

    public MainViewModel ViewModel => App.MainViewModel;

    public AboutPage()
    {
        InitializeComponent();
    }

    private static async System.Threading.Tasks.Task OpenExternalUriAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return;
        }
        catch
        {
        }

        try
        {
            await Launcher.LaunchUriAsync(uri);
        }
        catch
        {
        }
    }

    private async void LinkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string url)
        {
            await OpenExternalUriAsync(url);
        }
    }

    private async void BtnDonate_Click(object sender, RoutedEventArgs e)
    {
        bool en = ViewModel.IsEnglish;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = en ? "Support Zapret FK Author" : "Поддержка автора Zapret FK",
            Content = en
                ? "Thank you for supporting the project! You can support the author directly via DonationAlerts."
                : "Спасибо за поддержку проекта! Вы можете поддержать автора на DonationAlerts.",
            PrimaryButtonText = en ? "Open DonationAlerts" : "Открыть DonationAlerts",
            CloseButtonText = en ? "Close" : "Закрыть",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await OpenExternalUriAsync(DonateUrl);
        }
    }

    private async void BtnTryCli_Click(object sender, RoutedEventArgs e)
    {
        bool en = ViewModel.IsEnglish;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Zapret FK CLI",
            Content = en
                ? "Choose how to install the lightweight console version (Zapret FK CLI):"
                : "Выберите способ получения облегчённой консольной версии (Zapret FK CLI):",
            PrimaryButtonText = en ? "Via PowerShell" : "Через PowerShell",
            SecondaryButtonText = en ? "Download from GitHub" : "Скачать с GitHub",
            CloseButtonText = en ? "Cancel" : "Отмена",
            DefaultButton = ContentDialogButton.Primary
        };

        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            LaunchPowerShellInstallerNonElevated();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            if (!string.IsNullOrWhiteSpace(CliReleaseUrl))
            {
                await OpenExternalUriAsync(CliReleaseUrl);
                return;
            }

            var noUrlDialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = "GitHub Zapret FK CLI",
                Content = en
                    ? "The Zapret FK CLI GitHub repository link will be added soon."
                    : "Ссылка на GitHub-репозиторий Zapret FK CLI скоро будет добавлена.",
                CloseButtonText = en ? "OK" : "Понятно"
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
