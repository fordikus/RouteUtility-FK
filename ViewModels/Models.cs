using CommunityToolkit.Mvvm.ComponentModel;

namespace ZapretFK.ViewModels;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
    System
}

public partial class DiagnosticServiceItem : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Domain { get; init; } = string.Empty;
    public bool IsCustom { get; init; }
    public string? PresetKey { get; init; }

    [ObservableProperty]
    private string? iconPath;

    [ObservableProperty]
    private string vectorType = "Globe"; // YouTube | Discord | Twitch | Cloudflare | Image | Globe

    [ObservableProperty]
    private string statusText = "Доступен";

    [ObservableProperty]
    private string latencyText = "HTTP 200 · 27 мс";

    [ObservableProperty]
    private bool isReachable = true;

    [ObservableProperty]
    private bool isChecking;

    [ObservableProperty]
    private int latencyMs = 27;

    internal int ConsecutiveFailures { get; set; }
}

public partial class QuickPresetSiteItem : ObservableObject
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Domain { get; init; } = string.Empty;
    public string IconPath { get; init; } = string.Empty;

    [ObservableProperty]
    private bool isAvailable = true;
}

public partial class DnsPresetItem : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string PrimaryIp { get; init; } = string.Empty;
    public string SecondaryIp { get; init; } = string.Empty;
    public string EndpointsText => $"{PrimaryIp} / {SecondaryIp}";

    [ObservableProperty]
    private string name = string.Empty;

    [ObservableProperty]
    private string description = string.Empty;

    [ObservableProperty]
    private string pingText = "—";

    [ObservableProperty]
    private int pingMs = -1;

    [ObservableProperty]
    private bool isActive;

    public void NotifyPingThemeRefresh() => OnPropertyChanged(nameof(PingMs));
}
