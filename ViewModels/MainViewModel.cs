using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using ZapretFK.Services;

namespace ZapretFK.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly Dictionary<int, string> _listBuffers = new();
    private readonly List<string> _recentActions = new();
    private readonly WinwsService _winwsService = new();
    private readonly Dictionary<string, UpdateCheckOutcome> _latestUpdates = new(StringComparer.OrdinalIgnoreCase);

    private const int AutoSaveDebounceMs = 2000;

    private DispatcherQueue? _uiDispatcher;
    private DispatcherQueueTimer? _statusPollTimer;
    private CancellationTokenSource? _listSaveCts;
    private int _pendingListSaveTabIndex = -1;
    private CancellationTokenSource? _hostsSaveCts;
    private CancellationTokenSource? _restartCoalesceCts;
    private string? _pendingHostsSnapshot;
    private bool _isSuppressingHostsAutoSave;
    private bool _isRefreshingTgStats;
    private bool _isProbingTgConnectivity;
    private long _lastTgDaemonLogSeq;
    private Action<bool>? _setWindowVisibleCallback;
    private bool _backendInitialized;
    private bool _vpnDismissedThisSession;
    private bool _updateBannerDismissedThisSession;
    private bool _foreignZapretHandled;
    private bool _conflictDismissedThisSession;
    private bool _isSyncingNetworkCompat;
    private SystemConflictReport _lastConflictReport;
    private bool _isDnsPingRefreshing;
    private bool _isSyncingStatusSnapshot;
    private bool _isDiagnosticsRunning;
    private string _lastLoadedHostsText = string.Empty;
    private string? _preSearchListSnapshot;
    private bool _isSuppressingTextBufferSync;
    private bool _isLoadingSettings;
    private bool _isApplyingAutoSelectResult;

    private long _lastFullDiagnosticsTick;
    private long _lastDiagnosticsConfigSaveTick;
    private bool _dnsPingSavedOnce;

    public WinwsService Winws => _winwsService;

    private static readonly HashSet<string> PersistedPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(ThemeIndex),
        nameof(LanguageIndex),
        nameof(CurrentStrategy),
        nameof(GameFilterIndex),
        nameof(IpSetFilterIndex),
        nameof(AutostartWinws),
        nameof(AutostartApp),
        nameof(StartMinimized),
        nameof(MinimizeToTrayOnClose),
        nameof(AutostartProxy),
        nameof(TraySubmenuStrategies),
        nameof(TraySubmenuGameFilter),
        nameof(TraySubmenuIpsetFilter),
        nameof(TraySubmenuOpen),
        nameof(TrayTools),
        nameof(TrayQuickSettings),
        nameof(FlushDnsOnStart),
        nameof(DisableQuic),
        nameof(WinDivertNetworkOptimization),
        nameof(AutoSelectFullMode),
        nameof(EnableLogging),
        nameof(AutoCheckUpdates),
        nameof(AutoInstallUpdates),
        nameof(HardwareAcceleration),
        nameof(TgAutoStart),
        nameof(TgCfProxyFallback),
        nameof(TgPort),
        nameof(TgHost),
        nameof(TgDcIps),
        nameof(TgPoolSize),
        nameof(TgBufferKb),
        nameof(TgCfDomains),
        nameof(TgWorkerDomains),
        nameof(TgFakeTlsDomain),
        nameof(TgForceTestDc),
        nameof(TgProxyProtocol),
        nameof(TgNoSecure),
        nameof(TgNoDirect)
    };

    private const string DefaultBypassDomains =
        "# === Discord ===\r\ndis.gd\r\ndiscord.co\r\ndiscord.com\r\ndiscord.gg\r\ndiscord.media\r\ndiscordapp.com\r\ndiscordapp.net\r\ndiscordcdn.com\r\ndiscord-attachments-uploads-prd.storage.googleapis.com\r\n\r\n" +
        "# === Google & YouTube ===\r\ngooglevideo.com\r\nyoutube.com\r\nyoutu.be\r\nytimg.com\r\nggpht.com\r\ngemini.google.com\r\n\r\n" +
        "# === Games & Other Services ===\r\nepicgames.com\r\nrocketleague.com\r\nroblox.com\r\ntwitter.com\r\nx.com\r\ninstagram.com";

    private const string DefaultExcludedDomains =
        "# Домены, трафик которых направляется напрямую в обход WinDivert\r\n*.ru\r\n*.su\r\ngosuslugi.ru\r\nsberbank.ru\r\ntbank.ru\r\nyandex.ru\r\nvk.com\r\nmail.ru\r\nozon.ru\r\nwildberries.ru";

    private const string DefaultExcludedIps =
        "# Локальные подсети и диапазоны исключений\r\n127.0.0.0/8\r\n10.0.0.0/8\r\n172.16.0.0/12\r\n192.168.0.0/16";

    // =====================================================================
    // 1. Core Service & Home Dashboard State
    // =====================================================================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZapretStatusTitle))]
    [NotifyPropertyChangedFor(nameof(ZapretStatusSubtitle))]
    [NotifyPropertyChangedFor(nameof(HeroActionText))]
    [NotifyPropertyChangedFor(nameof(HeroActionGlyph))]
    [NotifyPropertyChangedFor(nameof(HeroActionBackground))]
    [NotifyPropertyChangedFor(nameof(HeroActionBorder))]
    [NotifyPropertyChangedFor(nameof(HeroActionForeground))]
    [NotifyPropertyChangedFor(nameof(HeroActionIconForeground))]
    [NotifyPropertyChangedFor(nameof(StatusServiceColor))]
    [NotifyPropertyChangedFor(nameof(StatusServiceGlow))]
    [NotifyPropertyChangedFor(nameof(StatusProcessColor))]
    [NotifyPropertyChangedFor(nameof(StatusProcessGlow))]
    [NotifyPropertyChangedFor(nameof(HeaderBrandDotColor))]
    [NotifyPropertyChangedFor(nameof(HeaderBrandDotGlow))]
    [NotifyPropertyChangedFor(nameof(PadlockWrapBackground))]
    [NotifyPropertyChangedFor(nameof(PadlockWrapBorder))]
    [NotifyPropertyChangedFor(nameof(PadlockBodyFill))]
    private bool isZapretRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusDriverColor))]
    [NotifyPropertyChangedFor(nameof(StatusDriverGlow))]
    private bool isDriverLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusAdminColor))]
    [NotifyPropertyChangedFor(nameof(StatusAdminGlow))]
    private bool isAdmin = ProcessRunner.IsAdministrator();

    [ObservableProperty]
    private string currentStrategy = "general ALT11";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotAutoSelectingStrategy))]
    [NotifyPropertyChangedFor(nameof(CanUseStrategyControls))]
    [NotifyPropertyChangedFor(nameof(AutoSelectButtonText))]
    [NotifyPropertyChangedFor(nameof(StrategyStatusLineText))]
    private bool isAutoSelectingStrategy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrategyStatusLineText))]
    private string autoSelectStatusText = string.Empty;

    [ObservableProperty]
    private double autoSelectProgressPercent;

    [ObservableProperty]
    private bool autoSelectFullMode;

    [ObservableProperty]
    private bool winDivertNetworkOptimization;

    public string LastListsSavedUtc { get; set; } = string.Empty;
    public string LastHostsSavedUtc { get; set; } = string.Empty;
    public string LastHostsSnapshot { get; set; } = string.Empty;
    public string LastDnsAppliedUtc { get; set; } = string.Empty;
    public string LastAppliedDnsAdapter { get; set; } = string.Empty;
    public string LastDiagnosticsCheckUtc { get; set; } = string.Empty;
    public bool LastZapretActiveIntent { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotTogglingNetworkCompat))]
    private bool isTogglingNetworkCompat;

    public bool IsNotTogglingNetworkCompat => !IsTogglingNetworkCompat;

    public bool IsNotAutoSelectingStrategy => !IsAutoSelectingStrategy;
    public bool IsZapretControlEnabled => !IsForeignZapretBannerVisible;
    public double ZapretControlOpacity => IsForeignZapretBannerVisible ? 0.48 : 1.0;
    public bool CanUseStrategyControls => IsNotAutoSelectingStrategy && IsZapretControlEnabled;
    public string AutoSelectButtonText => IsAutoSelectingStrategy
        ? L("Подбор стратегии...", "Selecting strategy...")
        : L("Автоподбор оптимальной стратегии", "Auto-select best strategy");

    public string StrategyStatusLineText => !string.IsNullOrWhiteSpace(AutoSelectStatusText)
        ? AutoSelectStatusText
        : L("Текущий рабочий пресет параметров ядра winws", "Active winws engine preset");

    [ObservableProperty]
    private bool isVpnAlertVisible;

    [ObservableProperty]
    private string vpnAlertSubtitle = "Может мешать работе Zapret";

    [ObservableProperty]
    private int gameFilterIndex = 0;

    [ObservableProperty]
    private int ipSetFilterIndex = 0;

    [ObservableProperty]
    private int selectedListTabIndex = 0;

    [ObservableProperty]
    private string searchDomainQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DomainsCount))]
    private string domainsRawText = string.Empty;

    [ObservableProperty]
    private Visibility logsVisibility = Visibility.Visible;

    [ObservableProperty]
    private string listsAutoSaveStatusText = "Автосохранение · 2 с";

    [ObservableProperty]
    private string? listActionBannerMessage;

    [ObservableProperty]
    private bool isListActionBannerOpen;

    public string ZapretStatusTitle => IsForeignZapretBannerVisible
        ? (IsEnglish ? "External Zapret active" : "Занят сторонним Zapret")
        : (IsZapretRunning
            ? (IsEnglish ? "ZAPRET running" : "ZAPRET запущен")
            : (IsEnglish ? "ZAPRET stopped" : "ZAPRET остановлен"));

    public string ZapretStatusSubtitle => IsForeignZapretBannerVisible
        ? (IsEnglish ? "Control not taken — click 'Take control'" : "Управление не взято — нажмите «Взять управление»")
        : (IsZapretRunning
            ? (IsEnglish ? "Traffic filtering via WinDivert" : "Фильтрация трафика через WinDivert")
            : (IsEnglish ? "winws and WinDivert services stopped" : "Службы winws и WinDivert остановлены"));

    public string HeroActionText => IsZapretRunning
        ? (IsEnglish ? "Stop" : "Остановить")
        : (IsEnglish ? "Start" : "Запустить");

    public string HeroActionGlyph => IsZapretRunning ? "\uE73B" : "\uE768";
    public string HeroActionBackground => IsZapretRunning ? "#25E81123" : "#0078D4";
    public string HeroActionBorder => IsZapretRunning ? "#55F87171" : "#3360CDFF";
    public string HeroActionForeground => "#FFFFFF";
    public string HeroActionIconForeground => IsZapretRunning ? "#FF6B6B" : "#FFFFFF";

    public string StatusServiceColor => IsZapretRunning ? "#22C55E" : "#666666";
    public double StatusServiceGlow => IsZapretRunning ? 1.0 : 0.0;
    public string StatusDriverColor => IsDriverLoaded ? "#22C55E" : "#666666";
    public double StatusDriverGlow => IsDriverLoaded ? 1.0 : 0.0;
    public string StatusProcessColor => IsZapretRunning ? "#22C55E" : "#666666";
    public double StatusProcessGlow => IsZapretRunning ? 1.0 : 0.0;
    public string StatusAdminColor => IsAdmin ? "#22C55E" : "#EAB308";
    public double StatusAdminGlow => IsAdmin ? 1.0 : 0.0;
    public string HeaderBrandDotColor => IsZapretRunning ? "#22C55E" : "#666666";
    public double HeaderBrandDotGlow => IsZapretRunning ? 1.0 : 0.0;
    public string PadlockWrapBackground => IsZapretRunning ? "#1A00A2FF" : "#0AFFFFFF";
    public string PadlockWrapBorder => IsZapretRunning ? "#5960CDFF" : "#18FFFFFF";
    public string PadlockBodyFill => IsZapretRunning ? "#0084FF" : "#38404A";

    public int DomainsCount
    {
        get
        {
            if (string.IsNullOrWhiteSpace(DomainsRawText))
            {
                return 0;
            }
            return DomainsRawText
                .Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Count(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'));
        }
    }

    public ObservableCollection<string> StrategyPresets { get; } = new()
    {
        "general",
        "general ALT",
        "general ALT2",
        "general ALT3",
        "general ALT4",
        "general ALT5",
        "general ALT6",
        "general ALT7",
        "general ALT8",
        "general ALT9",
        "general ALT10",
        "general ALT11",
        "general ALT12",
        "general ALT13",
        "general EXP",
        "general FAKE TLS AUTO",
        "general FAKE TLS AUTO ALT",
        "general FAKE TLS AUTO ALT2",
        "general FAKE TLS AUTO ALT3",
        "general SIMPLE FAKE",
        "general SIMPLE FAKE ALT",
        "general SIMPLE FAKE ALT2"
    };

    public ObservableCollection<LogEntry> LogItems { get; } = new();

    // =====================================================================
    // 2. Navigation Labels & Localization
    // =====================================================================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnglish))]
    [NotifyPropertyChangedFor(nameof(NavHomeLabel))]
    [NotifyPropertyChangedFor(nameof(NavDiagnosticsLabel))]
    [NotifyPropertyChangedFor(nameof(NavTgProxyLabel))]
    [NotifyPropertyChangedFor(nameof(NavDnsLabel))]
    [NotifyPropertyChangedFor(nameof(NavHostsLabel))]
    [NotifyPropertyChangedFor(nameof(NavUpdatesLabel))]
    [NotifyPropertyChangedFor(nameof(NavSettingsLabel))]
    [NotifyPropertyChangedFor(nameof(NavAboutLabel))]
    [NotifyPropertyChangedFor(nameof(ZapretStatusTitle))]
    [NotifyPropertyChangedFor(nameof(ZapretStatusSubtitle))]
    [NotifyPropertyChangedFor(nameof(HeroActionText))]
    private int languageIndex = 0;

    public bool IsEnglish => LanguageIndex == 1;

    public string NavHomeLabel => IsEnglish ? "Home" : "Главная";
    public string NavDiagnosticsLabel => IsEnglish ? "Diagnostics" : "Диагностика";
    public string NavTgProxyLabel => IsEnglish ? "Telegram proxy" : "Телеграм прокси";
    public string NavDnsLabel => "DNS";
    public string NavHostsLabel => "Hosts";
    public string NavUpdatesLabel => IsEnglish ? "Updates" : "Обновления";
    public string NavSettingsLabel => IsEnglish ? "Settings" : "Настройки";
    public string NavAboutLabel => IsEnglish ? "About" : "О приложении";

    // =====================================================================
    // 3. Diagnostics State (Unified Grid + Disappearing Quick Buttons)
    // =====================================================================
    [ObservableProperty]
    private string newCustomSiteUrl = string.Empty;

    [ObservableProperty]
    private string dnsPurityStatus = "Заглушек нет";

    [ObservableProperty]
    private string dnsPurityDescription = "Проверка соответствия системного DNS и публичных резолверов...";

    [ObservableProperty]
    private int dnsPuritySeverity;

    [ObservableProperty]
    private string packetLossStatus = "0% потерь";

    [ObservableProperty]
    private string packetLossDescription = "Ожидание замера доставки пакетов до 1.1.1.1 / 8.8.8.8 / 77.88.8.8...";

    [ObservableProperty]
    private int packetLossSeverity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotRestartingInternet))]
    [NotifyPropertyChangedFor(nameof(RestartInternetButtonText))]
    private bool isRestartingInternet;

    public bool IsNotRestartingInternet => !IsRestartingInternet;
    public string RestartInternetButtonText => IsRestartingInternet
        ? L("Перезапуск...", "Restarting...")
        : L("Перезапустить интернет", "Restart network");

    public ObservableCollection<DiagnosticServiceItem> DiagnosticServices { get; } = new()
    {
        new DiagnosticServiceItem { Id = "youtube", Name = "YouTube", Domain = "www.youtube.com", VectorType = "YouTube", StatusText = "Доступен", LatencyText = "HTTP 200 · 27 мс", LatencyMs = 27, IsReachable = true },
        new DiagnosticServiceItem { Id = "discord", Name = "Discord", Domain = "discord.com", VectorType = "Discord", StatusText = "Доступен", LatencyText = "HTTP 200 · 34 мс", LatencyMs = 34, IsReachable = true },
        new DiagnosticServiceItem { Id = "twitch", Name = "Twitch", Domain = "www.twitch.tv", VectorType = "Twitch", StatusText = "Доступен", LatencyText = "HTTP 405 · 35 мс", LatencyMs = 35, IsReachable = true },
        new DiagnosticServiceItem { Id = "cloudflare", Name = "Cloudflare", Domain = "www.cloudflare.com", VectorType = "Cloudflare", StatusText = "Доступен", LatencyText = "HTTP 200 · 24 мс", LatencyMs = 24, IsReachable = true }
    };

    public ObservableCollection<QuickPresetSiteItem> QuickPresetSites { get; } = new()
    {
        new QuickPresetSiteItem { Key = "github", Label = "GitHub", Domain = "github.com", IconPath = "ms-appx:///Assets/icons/icons8-github-48.png", IsAvailable = true },
        new QuickPresetSiteItem { Key = "spotify", Label = "Spotify", Domain = "spotify.com", IconPath = "ms-appx:///Assets/icons/icons8-spotify-48.png", IsAvailable = true },
        new QuickPresetSiteItem { Key = "faceit", Label = "Faceit", Domain = "faceit.com", IconPath = "ms-appx:///Assets/icons/icons8-faceit-24.png", IsAvailable = true },
        new QuickPresetSiteItem { Key = "roblox", Label = "Roblox", Domain = "roblox.com", IconPath = "ms-appx:///Assets/icons/icons8-roblox-48.png", IsAvailable = true }
    };

    public string DiagnosticsSummaryText
    {
        get
        {
            int total = DiagnosticServices.Count;
            int ok = DiagnosticServices.Count(s => s.IsReachable);
            return total > 0 && ok == total
                ? L("Все узлы в сети", "All nodes online")
                : L($"{ok}/{total} узлов доступно", $"{ok}/{total} nodes online");
        }
    }

    // =====================================================================
    // 4. Telegram Proxy State
    // =====================================================================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgProxyStatusText))]
    [NotifyPropertyChangedFor(nameof(CanStartTgProxy))]
    [NotifyPropertyChangedFor(nameof(CanStopTgProxy))]
    private bool isTgProxyRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartTgProxy))]
    [NotifyPropertyChangedFor(nameof(CanStopTgProxy))]
    [NotifyPropertyChangedFor(nameof(CanRestartTgProxy))]
    private bool isTgProxyBusy;

    public bool CanStartTgProxy => !IsTgProxyRunning && !IsTgProxyBusy;
    public bool CanStopTgProxy => IsTgProxyRunning && !IsTgProxyBusy;
    public bool CanRestartTgProxy => !IsTgProxyBusy;
    public string TgProxyStatusText => IsTgProxyRunning
        ? L("Запущен", "Running")
        : L("Остановлен", "Stopped");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgProxyAddressText))]
    [NotifyPropertyChangedFor(nameof(TgProxyLink))]
    private string tgHost = "127.0.0.1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgProxyAddressText))]
    [NotifyPropertyChangedFor(nameof(TgProxyLink))]
    private int tgPort = 1443;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgProxyLink))]
    private string tgSecret = "fbe0ef2d648014f07fb6f0e41aa2ec03";

    [ObservableProperty]
    private string tgProxyConnectionsText = "0 акт. / 0 всего";

    [ObservableProperty]
    private string tgProxyTrafficText = "0 Б ↑ 0 Б ↓";

    public string TgProxyAddressText => $"{TgHost}:{TgPort}";
    public string TgProxyLink => TgWsProxyService.BuildTgLink(TgHost, TgPort, TgSecret, TgFakeTlsDomain);

    [ObservableProperty] private int tgDcPingMs = -1;
    [ObservableProperty] private string tgDcPingText = "—";
    [ObservableProperty] private string tgDcEndpoint = "DC2 · 149.154.167.220";
    [ObservableProperty] private string tgWsStatusText = "Проверка...";
    [ObservableProperty] private int tgWsSeverity = 1;
    [ObservableProperty] private string tgWsHostLabel = "kws2.web.telegram.org";

    public string TgRouteValueText => TgNoDirect
        ? L($"Только CF · пул {TgPoolSize} · {TgBufferKb} КБ", $"CF only · pool {TgPoolSize} · {TgBufferKb} KB")
        : (TgCfProxyFallback
            ? L($"Прямой WS + CF · пул {TgPoolSize} · {TgBufferKb} КБ", $"Direct WS + CF · pool {TgPoolSize} · {TgBufferKb} KB")
            : L($"Прямой WS · пул {TgPoolSize} · {TgBufferKb} КБ", $"Direct WS · pool {TgPoolSize} · {TgBufferKb} KB"));

    [ObservableProperty] private bool tgAutoStart = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgRouteValueText))]
    private bool tgCfProxyFallback = true;

    [ObservableProperty] private string tgDcIps = "2:149.154.167.220, 4:149.154.167.220";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgRouteValueText))]
    private int tgPoolSize = 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgRouteValueText))]
    private int tgBufferKb = 256;

    [ObservableProperty] private string tgCfDomains = string.Empty;
    [ObservableProperty] private string tgWorkerDomains = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgProxyLink))]
    private string tgFakeTlsDomain = string.Empty;

    [ObservableProperty] private bool tgForceTestDc = false;
    [ObservableProperty] private bool tgProxyProtocol = false;
    [ObservableProperty] private bool tgNoSecure = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgRouteValueText))]
    private bool tgNoDirect = false;

    [ObservableProperty] private string tgBannerMessage = string.Empty;
    [ObservableProperty] private bool isTgBannerOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TgBannerSeverity))]
    private bool isTgBannerError;

    public InfoBarSeverity TgBannerSeverity => IsTgBannerError ? InfoBarSeverity.Error : InfoBarSeverity.Success;

    // =====================================================================
    // 5. DNS State
    // =====================================================================
    [ObservableProperty]
    private string currentDnsName = "По умолчанию";

    [ObservableProperty]
    private string currentDnsSubtitle = string.Empty;

    [ObservableProperty]
    private string dnsBannerMessage = string.Empty;

    [ObservableProperty]
    private bool isDnsBannerOpen;

    public ObservableCollection<DnsPresetItem> DnsPresets { get; } = new()
    {
        new DnsPresetItem { Id = "cloudflare", Name = "Cloudflare", PrimaryIp = "1.1.1.1", SecondaryIp = "1.0.0.1", PingText = "—", PingMs = -1, Description = "Максимальная скорость, защита от слежки провайдера и обход цензуры." },
        new DnsPresetItem { Id = "google", Name = "Google", PrimaryIp = "8.8.8.8", SecondaryIp = "8.8.4.4", PingText = "—", PingMs = -1, Description = "Глобальная надежность и высочайшая доступность узлов Google." },
        new DnsPresetItem { Id = "yandex", Name = "Яндекс", PrimaryIp = "77.88.8.8", SecondaryIp = "77.88.8.1", PingText = "—", PingMs = -1, Description = "Быстрый российский DNS с серверами по всей РФ и защитой от вредоносных сайтов." },
        new DnsPresetItem { Id = "quad9", Name = "Quad9", PrimaryIp = "9.9.9.9", SecondaryIp = "149.112.112.112", PingText = "—", PingMs = -1, Description = "Швейцарский фонд приватности, блокировка угроз безопасности и вирусов." },
        new DnsPresetItem { Id = "adguard", Name = "AdGuard", PrimaryIp = "94.140.14.14", SecondaryIp = "94.140.15.15", PingText = "—", PingMs = -1, Description = "Фильтрация рекламы, трекеров и вредоносных фишинговых сайтов." },
        new DnsPresetItem { Id = "comss", Name = "comss.one", PrimaryIp = "92.223.65.56", SecondaryIp = "92.223.65.57", PingText = "—", PingMs = -1, Description = "Оптимален для пользователей из РФ, помогает с заблокированными доменами." }
    };

    // =====================================================================
    // 7. Hosts Editor State
    // =====================================================================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostsStatsText))]
    private string hostsText = string.Empty;

    [ObservableProperty]
    private string hostsBannerMessage = string.Empty;

    [ObservableProperty]
    private bool isHostsBannerOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostsBannerSeverity))]
    private bool isHostsBannerError;

    [ObservableProperty]
    private string hostsSaveStatusText = "Автосохранение · 2 с";

    public InfoBarSeverity HostsBannerSeverity => IsHostsBannerError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
    public bool HostsHasUnsavedChanges => !string.Equals(
        HostsService.NormalizeLineEndings(HostsText),
        _lastLoadedHostsText,
        StringComparison.Ordinal);

    public string HostsStatsText
    {
        get
        {
            string[] lines = (HostsText ?? string.Empty).Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            int entries = lines.Count(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'));
            return L($"Стр: {lines.Length}  ·  Записей: {entries}", $"Lines: {lines.Length}  ·  Entries: {entries}");
        }
    }

    // =====================================================================
    // 8. Updates State
    // =====================================================================
    [ObservableProperty] private string installedFlowsealVersion = "v1.10.4";
    [ObservableProperty] private string installedTgProxyVersion = "v1.12.0";
    [ObservableProperty] private string flowsealUpdateStatus = "Проверка версии...";
    [ObservableProperty] private string coreUpdateStatus = "Проверка версии...";
    [ObservableProperty] private string tgProxyUpdateStatus = "Проверка версии...";
    [ObservableProperty] private string appUpdateStatus = $"Установлена версия {UpdatesService.CurrentAppVersion}";
    [ObservableProperty] private string flowsealActionButtonText = "Проверить";
    [ObservableProperty] private string coreActionButtonText = "Проверить";
    [ObservableProperty] private string tgProxyActionButtonText = "Проверить";
    [ObservableProperty] private string appActionButtonText = "Проверить";
    [ObservableProperty] private string updatesHeroTitle = "Проверка обновлений";
    [ObservableProperty] private string updatesLastCheckText = "Нажмите кнопку справа для проверки";
    [ObservableProperty] private bool isSidebarUpdateBannerVisible;
    [ObservableProperty] private string sidebarUpdateBannerTitle = "Доступно обновление";
    [ObservableProperty] private string sidebarUpdateBannerText = "Открыть Центр обновлений";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyUpdateChecking))]
    [NotifyPropertyChangedFor(nameof(IsUpdateCheckmarkVisible))]
    [NotifyPropertyChangedFor(nameof(CanCheckAllUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCheckFlowseal))]
    [NotifyPropertyChangedFor(nameof(CanCheckCore))]
    [NotifyPropertyChangedFor(nameof(CanCheckTgProxy))]
    [NotifyPropertyChangedFor(nameof(CanCheckApp))]
    private bool isCheckingUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyUpdateChecking))]
    [NotifyPropertyChangedFor(nameof(IsUpdateCheckmarkVisible))]
    [NotifyPropertyChangedFor(nameof(CanCheckAllUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCheckFlowseal))]
    private bool isCheckingFlowseal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyUpdateChecking))]
    [NotifyPropertyChangedFor(nameof(IsUpdateCheckmarkVisible))]
    [NotifyPropertyChangedFor(nameof(CanCheckAllUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCheckCore))]
    private bool isCheckingCore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyUpdateChecking))]
    [NotifyPropertyChangedFor(nameof(IsUpdateCheckmarkVisible))]
    [NotifyPropertyChangedFor(nameof(CanCheckAllUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCheckTgProxy))]
    private bool isCheckingTgProxy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyUpdateChecking))]
    [NotifyPropertyChangedFor(nameof(IsUpdateCheckmarkVisible))]
    [NotifyPropertyChangedFor(nameof(CanCheckAllUpdates))]
    [NotifyPropertyChangedFor(nameof(CanCheckApp))]
    private bool isCheckingApp;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdateCheckmarkVisible))]
    private bool isAllUpdatesVerifiedUpToDate;

    public bool IsAnyUpdateChecking => IsCheckingUpdates || IsCheckingFlowseal || IsCheckingCore || IsCheckingTgProxy || IsCheckingApp;
    public bool IsUpdateCheckmarkVisible => !IsAnyUpdateChecking && IsAllUpdatesVerifiedUpToDate;
    public bool CanCheckAllUpdates => !IsAnyUpdateChecking;
    public bool CanCheckFlowseal => !IsCheckingUpdates && !IsCheckingFlowseal;
    public bool CanCheckCore => !IsCheckingUpdates && !IsCheckingCore;
    public bool CanCheckTgProxy => !IsCheckingUpdates && !IsCheckingTgProxy;
    public bool CanCheckApp => !IsCheckingUpdates && !IsCheckingApp;

    // =====================================================================
    // 9. Settings State & Search
    // =====================================================================
    [ObservableProperty] private string settingsSearchQuery = string.Empty;
    [ObservableProperty] private int themeIndex = 0; // 0 = System (default), 1 = Dark, 2 = Light
    [ObservableProperty] private bool autostartWinws = true;
    [ObservableProperty] private bool autostartApp = false;
    [ObservableProperty] private bool startMinimized = false;
    [ObservableProperty] private bool minimizeToTrayOnClose = true;
    [ObservableProperty] private bool autostartProxy = true;

    [ObservableProperty] private bool traySubmenuStrategies = false;
    [ObservableProperty] private bool traySubmenuGameFilter = false;
    [ObservableProperty] private bool traySubmenuIpsetFilter = false;
    [ObservableProperty] private bool traySubmenuOpen = false;
    [ObservableProperty] private bool trayTools = false;
    [ObservableProperty] private bool trayQuickSettings = false;

    [ObservableProperty] private bool flushDnsOnStart = true;
    [ObservableProperty] private bool disableQuic = true;
    [ObservableProperty] private bool enableLogging = true;
    [ObservableProperty] private bool autoCheckUpdates = true;
    [ObservableProperty] private bool autoInstallUpdates = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHardwareAccelerationDisabled))]
    private bool hardwareAcceleration = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZapretStatusTitle))]
    [NotifyPropertyChangedFor(nameof(ZapretStatusSubtitle))]
    [NotifyPropertyChangedFor(nameof(IsZapretControlEnabled))]
    [NotifyPropertyChangedFor(nameof(ZapretControlOpacity))]
    [NotifyPropertyChangedFor(nameof(CanUseStrategyControls))]
    private bool isForeignZapretBannerVisible;

    [ObservableProperty]
    private string foreignZapretBannerText = string.Empty;

    [ObservableProperty]
    private bool isSystemConflictBannerVisible;

    [ObservableProperty]
    private string systemConflictTitle = string.Empty;

    [ObservableProperty]
    private string systemConflictDescription = string.Empty;

    [ObservableProperty]
    private bool canAutoFixSystemConflict;

    public bool IsHardwareAccelerationDisabled => !HardwareAcceleration;

    public MainViewModel()
    {
        AppPaths.EnsureRuntimeEnvironment();

        Dictionary<string, string> loadedStrategies = _winwsService.LoadStrategies();
        if (loadedStrategies.Count > 0)
        {
            StrategyPresets.Clear();
            foreach (string key in loadedStrategies.Keys)
            {
                StrategyPresets.Add(key);
            }
        }

        string list0 = WinwsService.ReadListFile("list-general.txt");
        string list1 = WinwsService.ReadListFile("list-exclude.txt");
        string list2 = WinwsService.ReadListFile("ipset-exclude.txt");

        _listBuffers[0] = string.IsNullOrEmpty(list0) ? DefaultBypassDomains : list0;
        _listBuffers[1] = string.IsNullOrEmpty(list1) ? DefaultExcludedDomains : list1;
        _listBuffers[2] = string.IsNullOrEmpty(list2) ? DefaultExcludedIps : list2;
        domainsRawText = _listBuffers[0];

        _isLoadingSettings = true;
        try
        {
            SettingsService.LoadInto(this);
            CoreUpdateStatus = L(
                $"Установлена версия ядра ({UpdatesService.ReadLocalCoreVersion(_winwsService.IsCurrentEngineV2())})",
                $"Installed engine version ({UpdatesService.ReadLocalCoreVersion(_winwsService.IsCurrentEngineV2())})");
        }
        finally
        {
            _isLoadingSettings = false;
        }

        ApplyLanguageRefresh();

        PropertyChanged += (_, e) =>
        {
            if (!_isLoadingSettings &&
                !string.IsNullOrEmpty(e.PropertyName) &&
                PersistedPropertyNames.Contains(e.PropertyName))
            {
                SettingsService.Save(this);
            }
        };

        LoadHostsFromSystem(force: true);
    }

    public async Task InitializeBackendAsync(DispatcherQueue uiDispatcher, Action<bool>? setWindowVisibleCallback = null)
    {
        _uiDispatcher = uiDispatcher;
        _setWindowVisibleCallback = setWindowVisibleCallback;
        if (_backendInitialized)
        {
            return;
        }
        _backendInitialized = true;

        AppPaths.EnsureRuntimeEnvironment((msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));

        await _winwsService.RunSilentDoctorAsync(DisableQuic, (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));

        ZapretStatusSnapshot snap = await _winwsService.GetStatusesAsync((msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
        ApplyStatusSnapshot(snap);

        bool blockedByForeign = await CheckForeignZapretAndPromptAsync();

        if (!blockedByForeign && AutostartWinws && !snap.ZapretServiceRunning && snap.WinwsExists)
        {
            ZapretStatusSnapshot started = await _winwsService.StartServiceAsync(
                CurrentStrategy,
                GameFilterIndex,
                IpSetFilterIndex,
                AutostartWinws,
                FlushDnsOnStart,
                DisableQuic,
                (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)),
                s => RunOnUi(() => ApplyStatusSnapshot(s)));
            ApplyStatusSnapshot(started);
        }
        else if (DisableQuic && IsAdmin && !snap.ZapretServiceRunning)
        {
            await _winwsService.ApplyQuicFirewallRuleAsync(true, (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
        }

        await RefreshTgProxyStatsAsync();
        if (!IsTgProxyRunning && (AutostartProxy || TgAutoStart))
        {
            await StartTgProxyAsync(silentIfRunning: true);
        }

        _ = AutostartService.SyncAutostartRegistrationAsync(AutostartApp, StartMinimized);
        StartStatusPollLoop();
        _ = RefreshDnsStatusAndPingAsync();
        _ = RefreshSystemEnvironmentStateAsync();
        _ = CheckAllDiagnosticsAsync(includeEnvironmentChecks: true);

        if (AutoCheckUpdates)
        {
            _ = CheckAllUpdatesAsync();
        }
    }

    private async Task<bool> CheckForeignZapretAndPromptAsync()
    {
        if (_foreignZapretHandled)
        {
            return false;
        }

        ForeignZapretInfo foreign = await _winwsService.CheckForeignZapretAsync();
        if (!foreign.HasForeign || string.IsNullOrWhiteSpace(foreign.ForeignPath))
        {
            return false;
        }

        _foreignZapretHandled = true;
        AppendLog("", $"Обнаружен сторонний Zapret: {foreign.ForeignPath}", LogLevel.Warning);

        // Give MainPage XamlRoot one brief tick to finish attaching after InitializeComponent
        for (int i = 0; i < 15 && App.MainWindow?.Content is FrameworkElement fe && fe.XamlRoot == null; i++)
        {
            await Task.Delay(80);
        }

        TaskCompletionSource<bool> tcs = new();
        RunOnUi(async () =>
        {
            try
            {
                bool res = await Views.MainPage.RequestForeignZapretDialogAsync(foreign.ForeignPath);
                tcs.TrySetResult(res);
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        });

        bool takeOver = await tcs.Task;
        if (takeOver)
        {
            bool ok = await _winwsService.TakeoverForeignZapretAsync((msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
            IsForeignZapretBannerVisible = !ok;
            ZapretStatusSnapshot afterSnap = await _winwsService.GetStatusesAsync();
            ApplyStatusSnapshot(afterSnap);
            return !ok;
        }

        ForeignZapretBannerText = foreign.ForeignPath;
        IsForeignZapretBannerVisible = true;
        AppendLog("", "Сторонний Zapret оставлен без изменений (перехватить можно в любое время)", LogLevel.Info);
        return true;
    }

    public void ShutdownBackendServices()
    {
        FlushPendingAutoSaves();
        try { _statusPollTimer?.Stop(); } catch { }
        // Telegram proxy runs in an independent headless daemon (--tg-proxy-daemon)
        // so it continues working even after Zapret FK closes.
    }

    public string[] GetCustomSitesSnapshot() => DiagnosticServices
        .Where(s => s.IsCustom)
        .Select(s => s.Domain)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public string GetListBufferSnapshot(int tabIndex)
        => _listBuffers.TryGetValue(tabIndex, out string? text) ? text : string.Empty;

    public void ApplyRestoredListBufferIfMissing(int tabIndex, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        string current = _listBuffers.TryGetValue(tabIndex, out string? cur) ? cur : string.Empty;
        if (string.IsNullOrWhiteSpace(current))
        {
            _listBuffers[tabIndex] = content;
            WinwsService.SaveListFile(WinwsService.GetListFileNameForTab(tabIndex), content, log: null);
            if (SelectedListTabIndex == tabIndex)
            {
                _isSuppressingTextBufferSync = true;
                DomainsRawText = content;
                _isSuppressingTextBufferSync = false;
            }
        }
    }

    public IReadOnlyList<string> GetRecentActionsSnapshot()
    {
        lock (_recentActions)
        {
            return _recentActions.ToArray();
        }
    }

    public void SetLoadedRecentActions(IEnumerable<string> actions)
    {
        lock (_recentActions)
        {
            _recentActions.Clear();
            foreach (string entry in actions)
            {
                if (!string.IsNullOrWhiteSpace(entry))
                {
                    _recentActions.Add(entry.Trim());
                }
            }
            while (_recentActions.Count > 20)
            {
                _recentActions.RemoveAt(0);
            }
        }
    }

    public void RecordAction(string description, bool persistImmediately = false)
    {
        if (string.IsNullOrWhiteSpace(description) || _isLoadingSettings)
        {
            return;
        }

        string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {description.Trim()}";
        lock (_recentActions)
        {
            if (_recentActions.Count > 0 &&
                _recentActions[^1].EndsWith(description.Trim(), StringComparison.Ordinal))
            {
                _recentActions[^1] = entry;
            }
            else
            {
                _recentActions.Add(entry);
            }
            while (_recentActions.Count > 20)
            {
                _recentActions.RemoveAt(0);
            }
        }

        if (persistImmediately)
        {
            SettingsService.Save(this);
        }
    }

    public void SetLoadedCustomSites(IEnumerable<string> domains)
    {
        foreach (string rawDomain in domains)
        {
            string clean = rawDomain.Trim();
            if (string.IsNullOrEmpty(clean) ||
                DiagnosticServices.Any(s => s.Domain.Equals(clean, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            QuickPresetSiteItem? preset = QuickPresetSites.FirstOrDefault(p =>
                p.Domain.Equals(clean, StringComparison.OrdinalIgnoreCase));
            if (preset != null)
            {
                preset.IsAvailable = false;
            }

            string? cachedIcon = preset?.IconPath ?? FaviconService.GetCachedIconUri(clean);
            var item = new DiagnosticServiceItem
            {
                Id = preset?.Key ?? clean,
                Name = clean,
                Domain = clean,
                IconPath = cachedIcon,
                VectorType = cachedIcon != null ? "Image" : "Globe",
                IsCustom = true,
                PresetKey = preset?.Key,
                StatusText = "Ожидание",
                LatencyText = "Подключение...",
                IsReachable = true
            };
            DiagnosticServices.Add(item);

            if (string.IsNullOrEmpty(cachedIcon))
            {
                _ = PopulateSiteIconAsync(item);
            }
        }
        OnPropertyChanged(nameof(DiagnosticsSummaryText));
    }

    private bool? _lastTrayRunning;
    private bool? _lastTrayVpn;

    private void StartStatusPollLoop()
    {
        if (_statusPollTimer != null || _uiDispatcher == null)
        {
            return;
        }

        _statusPollTimer = _uiDispatcher.CreateTimer();
        _statusPollTimer.Interval = TimeSpan.FromMilliseconds(5000);
        _statusPollTimer.Tick += async (_, _) =>
        {
            if (_isSyncingStatusSnapshot || !App.IsMainWindowVisibleAndRestored())
            {
                return;
            }
            _isSyncingStatusSnapshot = true;
            try
            {
                ZapretStatusSnapshot snap = await _winwsService.GetStatusesAsync();
                ApplyStatusSnapshot(snap);
                await RefreshTgProxyStatsAsync();
            }
            catch
            {
            }
            finally
            {
                _isSyncingStatusSnapshot = false;
            }
        };
        _statusPollTimer.Start();
    }

    private void ApplyStatusSnapshot(ZapretStatusSnapshot snap)
    {
        if (IsForeignZapretBannerVisible && !snap.ZapretServiceRunning && !snap.WinwsProcessRunning)
        {
            IsForeignZapretBannerVisible = false;
        }

        IsZapretRunning = !IsForeignZapretBannerVisible && (snap.ZapretServiceRunning || snap.WinwsProcessRunning);
        IsDriverLoaded = snap.WinDivertLoaded;
        IsAdmin = snap.IsAdmin;

        if (snap.VpnActive)
        {
            VpnAlertSubtitle = string.IsNullOrWhiteSpace(snap.VpnReason)
                ? L("Может мешать работе Zapret", "May interfere with Zapret")
                : L($"{snap.VpnReason} — может мешать работе Zapret", $"{snap.VpnReason} — may interfere with Zapret");
            if (!_vpnDismissedThisSession)
            {
                IsVpnAlertVisible = true;
            }
        }
        else
        {
            _vpnDismissedThisSession = false;
            IsVpnAlertVisible = false;
        }

        if (_lastTrayRunning != IsZapretRunning || _lastTrayVpn != snap.VpnActive)
        {
            _lastTrayRunning = IsZapretRunning;
            _lastTrayVpn = snap.VpnActive;
            App.TrayService?.UpdateStatus(IsZapretRunning, snap.VpnActive);
        }
    }

    // =====================================================================
    // Property Change Hooks
    // =====================================================================
    partial void OnHardwareAccelerationChanged(bool value)
    {
        if (_isLoadingSettings)
        {
            return;
        }

        App.SetHardwareAcceleration(value);
        AppendLog("", value
            ? "Аппаратное ускорение GPU включено для плавного интерфейса"
            : "Аппаратное ускорение GPU отключено пользователем (режим без GPU-эффектов)",
            value ? LogLevel.Info : LogLevel.Warning);
    }

    partial void OnThemeIndexChanged(int value)
    {
        if (_isLoadingSettings)
        {
            return;
        }

        ElementTheme target = value switch
        {
            1 => ElementTheme.Dark,
            2 => ElementTheme.Light,
            _ => ElementTheme.Default
        };
        App.SetAppTheme(target);
    }

    partial void OnSelectedListTabIndexChanged(int value)
    {
        FlushPendingListSave();

        if (!string.IsNullOrEmpty(SearchDomainQuery))
        {
            SearchDomainQuery = string.Empty;
        }

        _isSuppressingTextBufferSync = true;
        DomainsRawText = _listBuffers.TryGetValue(value, out string? buf) ? buf : DefaultBypassDomains;
        _isSuppressingTextBufferSync = false;
    }

    partial void OnDomainsRawTextChanged(string value)
    {
        if (!_isSuppressingTextBufferSync && string.IsNullOrEmpty(SearchDomainQuery))
        {
            int tabIdx = SelectedListTabIndex;
            string text = value ?? string.Empty;
            _listBuffers[tabIdx] = text;
            _pendingListSaveTabIndex = tabIdx;

            _listSaveCts?.Cancel();
            _listSaveCts?.Dispose();
            _listSaveCts = new CancellationTokenSource();
            CancellationToken ct = _listSaveCts.Token;
            ListsAutoSaveStatusText = "Автосохранение через 2 с...";

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(AutoSaveDebounceMs, ct);
                    WinwsService.SaveListFile(WinwsService.GetListFileNameForTab(tabIdx), text, log: null);
                    RunOnUi(() =>
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return;
                        }
                        if (_pendingListSaveTabIndex == tabIdx)
                        {
                            _pendingListSaveTabIndex = -1;
                        }
                        LastListsSavedUtc = DateTime.UtcNow.ToString("O");
                        ListsAutoSaveStatusText = $"Сохранено · {DateTime.Now:HH:mm:ss}";
                        SettingsService.Save(this);
                    });
                }
                catch
                {
                }
            }, ct);
        }
    }

    private void FlushPendingListSave()
    {
        if (_pendingListSaveTabIndex < 0)
        {
            return;
        }

        int tabIdx = _pendingListSaveTabIndex;
        _pendingListSaveTabIndex = -1;
        try { _listSaveCts?.Cancel(); } catch { }

        string text = _listBuffers.TryGetValue(tabIdx, out string? buf) ? buf : string.Empty;
        WinwsService.SaveListFile(WinwsService.GetListFileNameForTab(tabIdx), text, log: null);
        LastListsSavedUtc = DateTime.UtcNow.ToString("O");
        ListsAutoSaveStatusText = $"Сохранено · {DateTime.Now:HH:mm:ss}";
        SettingsService.Save(this);
    }

    public async Task FlushPendingHostsSaveAsync(bool allowElevationPrompt = true)
    {
        string? hostsPending = _pendingHostsSnapshot;
        if (hostsPending == null)
        {
            return;
        }

        _pendingHostsSnapshot = null;
        try { _hostsSaveCts?.Cancel(); } catch { }

        HostsService.HostsWriteResult res = await HostsService
            .SaveHostsAsync(hostsPending, allowElevationPrompt: allowElevationPrompt);
        RunOnUi(() =>
        {
            if (res.Success)
            {
                _lastLoadedHostsText = hostsPending;
                IsHostsBannerOpen = false;
                LastHostsSavedUtc = DateTime.UtcNow.ToString("O");
                LastHostsSnapshot = hostsPending;
                HostsSaveStatusText = $"Сохранено · {DateTime.Now:HH:mm:ss}";
            }
            else
            {
                _pendingHostsSnapshot = hostsPending;
                HostsSaveStatusText = "Ошибка сохранения";
                ShowHostsBanner($"Ошибка сохранения hosts: {res.Error}", isError: true);
            }
        });
    }

    private void FlushPendingAutoSaves()
    {
        FlushPendingListSave();

        string? hostsPending = _pendingHostsSnapshot;
        if (hostsPending != null)
        {
            _pendingHostsSnapshot = null;
            try { _hostsSaveCts?.Cancel(); } catch { }
            try
            {
                HostsService.HostsWriteResult res = HostsService
                    .SaveHostsAsync(hostsPending, allowElevationPrompt: true)
                    .GetAwaiter()
                    .GetResult();
                if (res.Success)
                {
                    _lastLoadedHostsText = hostsPending;
                    LastHostsSavedUtc = DateTime.UtcNow.ToString("O");
                    LastHostsSnapshot = hostsPending;
                }
                else
                {
                    _pendingHostsSnapshot = hostsPending;
                }
            }
            catch
            {
                _pendingHostsSnapshot = hostsPending;
            }
        }
    }

    partial void OnSearchDomainQueryChanged(string value)
    {
        string q = (value ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(q))
        {
            if (_preSearchListSnapshot != null)
            {
                _isSuppressingTextBufferSync = true;
                DomainsRawText = _preSearchListSnapshot;
                _isSuppressingTextBufferSync = false;
                _preSearchListSnapshot = null;
            }
            return;
        }

        _preSearchListSnapshot ??= _listBuffers.TryGetValue(SelectedListTabIndex, out string? buf)
            ? buf
            : DomainsRawText;

        string[] filtered = _preSearchListSnapshot
            .Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
            .Where(line => line.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        _isSuppressingTextBufferSync = true;
        DomainsRawText = string.Join(Environment.NewLine, filtered);
        _isSuppressingTextBufferSync = false;
    }

    partial void OnCurrentStrategyChanged(string value)
    {
        if (_isLoadingSettings)
        {
            return;
        }

        if (!_isApplyingAutoSelectResult && !IsAutoSelectingStrategy)
        {
            AutoSelectStatusText = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(value))
        {
            AppendLog("", $"Выбрана стратегия: {value}", LogLevel.Info);
            RecordAction($"Выбрана стратегия: {value}", persistImmediately: false);
            if (!_isApplyingAutoSelectResult && IsZapretRunning && !IsForeignZapretBannerVisible)
            {
                _ = RestartZapretWithCurrentSettingsAsync();
            }
        }
    }

    partial void OnGameFilterIndexChanged(int value)
    {
        if (_isLoadingSettings) return;
        string label = value switch { 1 => "TCP и UDP", 2 => "TCP", 3 => "UDP", _ => "Отключен" };
        AppendLog("", $"Игровой фильтр: {label}", LogLevel.Info);
        RecordAction($"Игровой фильтр: {label}", persistImmediately: false);
        if (IsZapretRunning && !IsForeignZapretBannerVisible)
        {
            _ = RestartZapretWithCurrentSettingsAsync();
        }
    }

    partial void OnIpSetFilterIndexChanged(int value)
    {
        if (_isLoadingSettings) return;
        WinwsService.ApplyIpsetFilterMode(value, (m, l) => RunOnUi(() => AppendLog("", m, l)));
        string label = value switch { 1 => "Загруженный", 2 => "Все IP", _ => "Отключен" };
        AppendLog("", $"IPSet фильтр: {label}", LogLevel.Info);
        RecordAction($"IPSet фильтр: {label}", persistImmediately: false);
        if (IsZapretRunning && !IsForeignZapretBannerVisible)
        {
            _ = RestartZapretWithCurrentSettingsAsync();
        }
    }

    partial void OnAutostartWinwsChanged(bool value)
    {
        if (_isLoadingSettings) return;
        _ = AutostartService.SetWinwsAutostartAsync(value, (m, l) => RunOnUi(() => AppendLog("", m, l)));
    }

    partial void OnAutostartAppChanged(bool value)
    {
        if (_isLoadingSettings) return;
        _ = AutostartService.SetAppAutostartAsync(value, StartMinimized, (m, l) => RunOnUi(() => AppendLog("", m, l)));
    }

    partial void OnStartMinimizedChanged(bool value)
    {
        if (_isLoadingSettings || !AutostartApp) return;
        _ = AutostartService.SetAppAutostartAsync(true, value, (m, l) => RunOnUi(() => AppendLog("", m, l)));
    }

    partial void OnDisableQuicChanged(bool value)
    {
        if (_isLoadingSettings) return;
        _ = _winwsService.ApplyQuicFirewallRuleAsync(value, (m, l) => RunOnUi(() => AppendLog("", m, l)));
    }

    partial void OnWinDivertNetworkOptimizationChanged(bool value)
    {
        if (_isLoadingSettings || _isSyncingNetworkCompat) return;
        _ = ToggleWinDivertNetworkOptimizationAsync(value);
    }

    private async Task ToggleWinDivertNetworkOptimizationAsync(bool enable)
    {
        IsTogglingNetworkCompat = true;
        try
        {
            bool ok = await SystemNetworkService.ApplyWinDivertNetworkOptimizationAsync(
                enable,
                (m, l) => RunOnUi(() => AppendLog("", m, l)));

            if (!ok)
            {
                RunOnUi(() =>
                {
                    _isSyncingNetworkCompat = true;
                    WinDivertNetworkOptimization = !enable;
                    _isSyncingNetworkCompat = false;
                });
            }
            else
            {
                await RefreshSystemEnvironmentStateAsync();
            }
        }
        finally
        {
            RunOnUi(() => IsTogglingNetworkCompat = false);
        }
    }

    private async Task RefreshSystemEnvironmentStateAsync()
    {
        try
        {
            Task<bool> compatTask = SystemNetworkService.IsWinDivertNetworkOptimizationActiveAsync();
            Task<SystemConflictReport> conflictsTask = SystemNetworkService.CheckSystemConflictsAsync();
            await Task.WhenAll(compatTask, conflictsTask);

            bool compatOn = compatTask.Result;
            SystemConflictReport report = conflictsTask.Result;

            RunOnUi(() =>
            {
                _isSyncingNetworkCompat = true;
                WinDivertNetworkOptimization = compatOn;
                _isSyncingNetworkCompat = false;

                _lastConflictReport = report;
                if (report.HasConflict)
                {
                    SystemConflictTitle = report.PrimaryTitle;
                    SystemConflictDescription = report.PrimaryDescription;
                    CanAutoFixSystemConflict = report.CanAutoFixPrimary;
                    if (!_conflictDismissedThisSession)
                    {
                        IsSystemConflictBannerVisible = true;
                    }
                    AppendLog("", $"Диагностика системы: {report.PrimaryTitle} — {report.PrimaryDescription}", LogLevel.Warning);
                }
                else
                {
                    _conflictDismissedThisSession = false;
                    IsSystemConflictBannerVisible = false;
                }
            });
        }
        catch
        {
        }
    }

    partial void OnAutostartProxyChanged(bool value)
    {
        if (_isLoadingSettings) return;
        TgAutoStart = value;
        AppendLog("", $"Автозапуск Telegram-прокси {(value ? "включён" : "выключен")}", LogLevel.Info);
    }

    partial void OnTgAutoStartChanged(bool value)
    {
        if (_isLoadingSettings) return;
        if (AutostartProxy != value)
        {
            AutostartProxy = value;
        }
    }

    partial void OnTgCfProxyFallbackChanged(bool value)
    {
        if (_isLoadingSettings) return;
        SettingsService.Save(this);
        AppendLog("", L($"CF-прокси fallback {(value ? "включён" : "выключен")}", $"CF proxy fallback {(value ? "enabled" : "disabled")}"), LogLevel.Info);
        if (IsTgProxyRunning)
        {
            _ = RestartTgProxyAsync();
        }
    }

    partial void OnTgNoDirectChanged(bool value)
    {
        if (_isLoadingSettings) return;
        if (value && !TgCfProxyFallback)
        {
            TgCfProxyFallback = true;
            return;
        }
        SettingsService.Save(this);
        AppendLog("", L(
            $"Режим Telegram-прокси: {(value ? "только через CF" : "прямой WS + CF")}",
            $"Telegram proxy mode: {(value ? "CF only" : "direct WS + CF")}"), LogLevel.Info);
        if (IsTgProxyRunning)
        {
            _ = RestartTgProxyAsync();
        }
    }

    private async Task RestartZapretWithCurrentSettingsAsync()
    {
        CancellationTokenSource cts;
        CancellationTokenSource? old = _restartCoalesceCts;
        _restartCoalesceCts = cts = new CancellationTokenSource();
        try { old?.Cancel(); old?.Dispose(); } catch { }

        try
        {
            await Task.Delay(75, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested)
        {
            return;
        }

        FlushPendingListSave();
        ZapretStatusSnapshot snap = await _winwsService.StartServiceAsync(
            CurrentStrategy,
            GameFilterIndex,
            IpSetFilterIndex,
            AutostartWinws,
            FlushDnsOnStart,
            DisableQuic,
            (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)),
            s => RunOnUi(() => ApplyStatusSnapshot(s)));
        ApplyStatusSnapshot(snap);
    }

    // =====================================================================
    // Home Commands
    // =====================================================================
    [RelayCommand]
    private async Task TakeoverForeignZapretAsync()
    {
        bool ok = await _winwsService.TakeoverForeignZapretAsync((msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
        if (!ok)
        {
            return;
        }

        IsForeignZapretBannerVisible = false;
        ZapretStatusSnapshot snap = await _winwsService.StartServiceAsync(
            CurrentStrategy,
            GameFilterIndex,
            IpSetFilterIndex,
            AutostartWinws,
            FlushDnsOnStart,
            DisableQuic,
            (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)),
            s => RunOnUi(() => ApplyStatusSnapshot(s)));
        ApplyStatusSnapshot(snap);
    }

    [RelayCommand]
    private async Task ToggleZapretAsync()
    {
        if (IsForeignZapretBannerVisible)
        {
            AppendLog("", "Управление занято сторонней копией — нажмите «Взять управление» в левой панели", LogLevel.Warning);
            return;
        }
        FlushPendingListSave();
        if (IsZapretRunning)
        {
            LastZapretActiveIntent = false;
            ZapretStatusSnapshot snap = await _winwsService.StopServiceAsync(
                silent: false,
                (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
            ApplyStatusSnapshot(snap);
            RecordAction("Zapret остановлен", persistImmediately: true);
        }
        else
        {
            LastZapretActiveIntent = true;
            ZapretStatusSnapshot snap = await _winwsService.StartServiceAsync(
                CurrentStrategy,
                GameFilterIndex,
                IpSetFilterIndex,
                AutostartWinws,
                FlushDnsOnStart,
                DisableQuic,
                (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)),
                s => RunOnUi(() => ApplyStatusSnapshot(s)));
            ApplyStatusSnapshot(snap);
            RecordAction($"Zapret запущен ({CurrentStrategy})", persistImmediately: true);
        }
    }

    [RelayCommand]
    private async Task RestartZapretAsync()
    {
        if (IsForeignZapretBannerVisible)
        {
            AppendLog("", "Управление занято сторонней копией — нажмите «Взять управление» в левой панели", LogLevel.Warning);
            return;
        }
        FlushPendingListSave();
        LastZapretActiveIntent = true;
        ZapretStatusSnapshot snap = await _winwsService.StartServiceAsync(
            CurrentStrategy,
            GameFilterIndex,
            IpSetFilterIndex,
            AutostartWinws,
            FlushDnsOnStart,
            DisableQuic,
            (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)),
            s => RunOnUi(() => ApplyStatusSnapshot(s)));
        ApplyStatusSnapshot(snap);
        RecordAction($"Zapret перезапущен ({CurrentStrategy})", persistImmediately: true);
    }

    [RelayCommand]
    private async Task DeleteServicesAsync()
    {
        if (IsForeignZapretBannerVisible)
        {
            AppendLog("", "Управление занято сторонней копией — нажмите «Взять управление» в левой панели", LogLevel.Warning);
            return;
        }
        ZapretStatusSnapshot snap = await _winwsService.DeleteServicesAsync(
            (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
        ApplyStatusSnapshot(snap);
    }

    [RelayCommand]
    private void DismissVpnAlert()
    {
        _vpnDismissedThisSession = true;
        IsVpnAlertVisible = false;
    }

    [RelayCommand]
    private async Task TurnOffVpnAsync()
    {
        await WinwsService.DisableVpnAsync((msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
        _vpnDismissedThisSession = false;
        ZapretStatusSnapshot snap = await _winwsService.GetStatusesAsync();
        ApplyStatusSnapshot(snap);
    }

    [RelayCommand]
    private void DismissSystemConflict()
    {
        _conflictDismissedThisSession = true;
        IsSystemConflictBannerVisible = false;
    }

    [RelayCommand]
    private async Task FixSystemConflictsAsync()
    {
        if (!_lastConflictReport.HasConflict)
        {
            await RefreshSystemEnvironmentStateAsync();
            return;
        }

        await SystemNetworkService.FixSystemConflictsAsync(
            _lastConflictReport,
            (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));

        _conflictDismissedThisSession = false;
        await RefreshSystemEnvironmentStateAsync();
    }

    [RelayCommand]
    private async Task AutoSelectStrategyAsync()
    {
        if (IsAutoSelectingStrategy || IsForeignZapretBannerVisible)
        {
            if (IsForeignZapretBannerVisible)
            {
                AppendLog("", "Автоподбор недоступен, пока управление не взято — нажмите «Взять управление»", LogLevel.Warning);
            }
            return;
        }

        FlushPendingListSave();
        bool fullMode = AutoSelectFullMode;
        IReadOnlyList<string> candidates = fullMode
            ? _winwsService.GetAllStrategyNames()
            : new[]
            {
                "general",
                "general ALT",
                "general ALT2",
                "general ALT5",
                "general ALT7",
                "general ALT9",
                "general ALT11",
                "general FAKE TLS AUTO"
            };

        if (candidates.Count == 0)
        {
            candidates = StrategyPresets.ToArray();
        }

        bool wasRunning = IsZapretRunning;
        string previousStrategy = CurrentStrategy;
        IsAutoSelectingStrategy = true;
        AutoSelectProgressPercent = 4;
        AutoSelectStatusText = fullMode
            ? $"Полная проверка ({candidates.Count} стратегий + DPI 16-20 КБ)..."
            : $"Быстрая проверка Discord и YouTube ({candidates.Count} стратегий)...";

        try
        {
            StrategyBenchmarkOutcome outcome = await _winwsService.RunAutoSelectBenchmarkAsync(
                candidates,
                GameFilterIndex,
                IpSetFilterIndex,
                includeDpi16To20KbSuite: fullMode,
                wasRunning,
                previousStrategy,
                AutostartWinws,
                FlushDnsOnStart,
                DisableQuic,
                (status, pct) => RunOnUi(() =>
                {
                    AutoSelectStatusText = status;
                    AutoSelectProgressPercent = pct;
                }),
                (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));

            AutoSelectProgressPercent = 100;

            if (!outcome.Completed)
            {
                AutoSelectStatusText = outcome.FailureReason;
            }
            else if (!outcome.HasAnyReachable)
            {
                AutoSelectStatusText = "Рабочих стратегий не найдено — проверьте VPN / сеть";
                AppendLog("", "Автоподбор не нашёл рабочей стратегии (Discord 0/4, YouTube 0/4) — проверьте VPN или провайдера", LogLevel.Error);
            }
            else
            {
                _isApplyingAutoSelectResult = true;
                try
                {
                    CurrentStrategy = outcome.BestPreset;
                }
                finally
                {
                    _isApplyingAutoSelectResult = false;
                }

                SettingsService.Save(this);
                string pingLabel = outcome.BestPingMs > 0 ? $"{outcome.BestPingMs} мс" : "OK";
                string dpiLabel = fullMode ? (outcome.Dpi16To20KbOk ? ", DPI 16-20KB OK" : ", DPI 16-20KB блок") : string.Empty;
                AutoSelectStatusText = $"Лучшая: {outcome.BestPreset} · DC {outcome.DiscordOk}/4 · YT {outcome.YouTubeOk}/4 · {pingLabel}";
                AppendLog("", $"Лучшая стратегия: {outcome.BestPreset} (Discord {outcome.DiscordOk}/4, YouTube {outcome.YouTubeOk}/4{dpiLabel}, отклик {pingLabel})", LogLevel.Success);
                RecordAction($"Автоподбор: {outcome.BestPreset} ({pingLabel})", persistImmediately: true);
            }

            ZapretStatusSnapshot snap = await _winwsService.GetStatusesAsync();
            ApplyStatusSnapshot(snap);
            await Task.Delay(240);
        }
        finally
        {
            IsAutoSelectingStrategy = false;
        }
    }

    [RelayCommand]
    private void SelectListTab(string indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
        {
            SelectedListTabIndex = idx;
        }
    }

    [RelayCommand]
    private void SortDomains()
    {
        if (!string.IsNullOrEmpty(SearchDomainQuery))
        {
            SearchDomainQuery = string.Empty;
        }

        string[] lines = DomainsRawText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        string[] sorted = lines
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .OrderBy(l => l.TrimStart().StartsWith('#') ? 0 : 1)
            .ThenBy(l => l.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        DomainsRawText = string.Join(Environment.NewLine, sorted);
        AppendLog("", "Список доменов сгруппирован и отсортирован", LogLevel.Info);
    }

    [RelayCommand]
    private void SortDomainsAlpha()
    {
        if (!string.IsNullOrEmpty(SearchDomainQuery))
        {
            SearchDomainQuery = string.Empty;
        }

        string[] lines = DomainsRawText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        string[] sorted = lines
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#'))
            .OrderBy(l => l.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToArray();

        DomainsRawText = string.Join(Environment.NewLine, sorted);
        AppendLog("", "Список отсортирован по алфавиту", LogLevel.Info);
    }

    [RelayCommand]
    private void ResetDomains()
    {
        SearchDomainQuery = string.Empty;
        _preSearchListSnapshot = null;

        string fileName = WinwsService.GetListFileNameForTab(SelectedListTabIndex);
        string def = WinwsService.ResetListFile(fileName, (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));
        if (string.IsNullOrEmpty(def))
        {
            def = SelectedListTabIndex switch
            {
                1 => DefaultExcludedDomains,
                2 => DefaultExcludedIps,
                _ => DefaultBypassDomains
            };
        }

        _listBuffers[SelectedListTabIndex] = def;
        _isSuppressingTextBufferSync = true;
        DomainsRawText = def;
        _isSuppressingTextBufferSync = false;
    }

    [RelayCommand]
    private void ClearLogs()
    {
        LogItems.Clear();
        AppendLog("", "Журнал очищен", LogLevel.System);
    }

    [RelayCommand]
    private void CopyLogs()
    {
        string text = string.Join(Environment.NewLine, LogItems.Select(l => $"{l.Timestamp} {l.Message}"));
        CopyTextToClipboard(text);
        AppendLog("", "Журнал скопирован в буфер обмена", LogLevel.Info);
    }

    [RelayCommand]
    private void ToggleLogsPanel()
    {
        LogsVisibility = LogsVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    // =====================================================================
    // Diagnostics Commands (Unified Grid + Disappearing Quick Chips)
    // =====================================================================
    [RelayCommand]
    private Task CheckServiceAsync(DiagnosticServiceItem? item)
        => CheckServiceCoreAsync(item, showCheckingText: false);

    private async Task CheckServiceCoreAsync(DiagnosticServiceItem? item, bool showCheckingText)
    {
        if (item == null || item.IsChecking)
        {
            return;
        }

        item.IsChecking = true;
        if (showCheckingText)
        {
            item.StatusText = L("Проверка...", "Checking...");
        }

        try
        {
            bool wasReachable = item.IsReachable;
            bool wasFullOk = string.Equals(item.StatusText, "Доступен", StringComparison.Ordinal) ||
                             string.Equals(item.StatusText, "Available", StringComparison.Ordinal);

            EndpointProbeResult res = await DiagnosticsService.CheckDiagnosticItemAsync(item);

            // Single warm retry prevents cold-DNS / minimize wake-up hiccups from flashing cards red or yellow
            if ((!res.Ok && wasReachable) ||
                (wasFullOk && res.Ok && !string.Equals(res.StatusLabel, "Доступен", StringComparison.Ordinal)))
            {
                await Task.Delay(240);
                EndpointProbeResult retry = await DiagnosticsService.CheckDiagnosticItemAsync(item);
                if (retry.Ok || !res.Ok)
                {
                    res = retry;
                }
            }

            if (res.Ok)
            {
                item.ConsecutiveFailures = 0;
            }
            else
            {
                item.ConsecutiveFailures++;
                if (wasReachable && item.ConsecutiveFailures < 2)
                {
                    // Keep last healthy state across one transient drop until next sweep confirms it
                    return;
                }
            }

            item.LatencyMs = res.LatencyMs;
            item.IsReachable = res.Ok;
            item.StatusText = LocalizeDiagnosticStatus(res.StatusLabel);
            item.LatencyText = LocalizeDiagnosticLatency(res.LatencyLabel);
            OnPropertyChanged(nameof(DiagnosticsSummaryText));
        }
        finally
        {
            item.IsChecking = false;
        }
    }

    public async Task CheckAllDiagnosticsAsync(bool includeEnvironmentChecks = true)
    {
        if (_isDiagnosticsRunning)
        {
            return;
        }

        long nowTick = Environment.TickCount64;
        if (includeEnvironmentChecks &&
            _lastFullDiagnosticsTick > 0 &&
            nowTick - _lastFullDiagnosticsTick < 8000 &&
            !DiagnosticServices.Any(s => string.Equals(s.StatusText, "Ожидание", StringComparison.Ordinal)))
        {
            return;
        }

        _isDiagnosticsRunning = true;
        try
        {
            Task[] itemTasks = DiagnosticServices.ToArray()
                .Select(item => CheckServiceCoreAsync(item, showCheckingText: false))
                .ToArray();

            if (includeEnvironmentChecks)
            {
                Task<DnsPurityResult> dnsTask = DiagnosticsService.CheckDnsPurityDetailedAsync();
                Task<PacketLossResult> lossTask = DiagnosticsService.MeasurePacketLossDetailedAsync();
                await Task.WhenAll(itemTasks.Append(dnsTask).Append(lossTask));
                DnsPurityResult dnsRes = dnsTask.Result;
                PacketLossResult lossRes = lossTask.Result;
                DnsPurityStatus = LocalizeDnsPurityStatus(dnsRes.StatusLabel);
                DnsPurityDescription = LocalizeDnsPurityDesc(dnsRes.Description);
                DnsPuritySeverity = dnsRes.Severity;
                PacketLossStatus = LocalizePacketLossStatus(lossRes.StatusLabel);
                PacketLossDescription = LocalizePacketLossDesc(lossRes.Description);
                PacketLossSeverity = lossRes.Severity;
                _lastFullDiagnosticsTick = Environment.TickCount64;
            }
            else
            {
                await Task.WhenAll(itemTasks);
            }

            OnPropertyChanged(nameof(DiagnosticsSummaryText));
            LastDiagnosticsCheckUtc = DateTime.UtcNow.ToString("O");
            if (includeEnvironmentChecks || Environment.TickCount64 - _lastDiagnosticsConfigSaveTick > 30_000)
            {
                _lastDiagnosticsConfigSaveTick = Environment.TickCount64;
                SettingsService.Save(this);
            }
        }
        finally
        {
            _isDiagnosticsRunning = false;
        }
    }

    [RelayCommand]
    private async Task RestartInternetAsync()
    {
        if (IsRestartingInternet)
        {
            return;
        }

        IsRestartingInternet = true;
        try
        {
            (bool ok, string adapter, string? err) = await SystemNetworkService.RestartActiveNetworkAdapterAsync(
                (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl)));

            if (ok)
            {
                RecordAction($"Перезапущен адаптер: {adapter}", persistImmediately: true);
                await Task.Delay(600);
                _lastFullDiagnosticsTick = 0;
                await Task.WhenAll(
                    CheckAllDiagnosticsAsync(includeEnvironmentChecks: true),
                    RefreshDnsStatusAndPingAsync(refreshAdapterInfo: true));
            }
            else if (!string.IsNullOrEmpty(err))
            {
                AppendLog("", $"Не удалось перезапустить интернет ({adapter}): {err}", LogLevel.Warning);
            }
        }
        finally
        {
            IsRestartingInternet = false;
        }
    }

    [RelayCommand]
    private async Task AddCustomSiteAsync()
    {
        string raw = (NewCustomSiteUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        string cleanDomain = raw
            .Replace("https://", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("http://", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Split('/')[0]
            .Trim();

        if (string.IsNullOrWhiteSpace(cleanDomain))
        {
            return;
        }

        if (DiagnosticServices.Any(s => s.Domain.Equals(cleanDomain, StringComparison.OrdinalIgnoreCase)))
        {
            NewCustomSiteUrl = string.Empty;
            return;
        }

        QuickPresetSiteItem? preset = QuickPresetSites.FirstOrDefault(p =>
            p.Domain.Equals(cleanDomain, StringComparison.OrdinalIgnoreCase));

        string? iconPath = preset?.IconPath ?? FaviconService.GetCachedIconUri(cleanDomain);
        if (preset != null)
        {
            preset.IsAvailable = false;
        }

        var item = new DiagnosticServiceItem
        {
            Id = cleanDomain,
            Name = cleanDomain,
            Domain = cleanDomain,
            IconPath = iconPath,
            VectorType = iconPath != null ? "Image" : "Globe",
            IsCustom = true,
            PresetKey = preset?.Key,
            StatusText = "Ожидание",
            LatencyText = "Подключение...",
            IsReachable = true
        };

        DiagnosticServices.Add(item);
        NewCustomSiteUrl = string.Empty;
        OnPropertyChanged(nameof(DiagnosticsSummaryText));
        RecordAction($"Добавлен сайт в диагностику: {cleanDomain}", persistImmediately: true);

        if (string.IsNullOrEmpty(iconPath))
        {
            _ = PopulateSiteIconAsync(item);
        }

        await CheckServiceAsync(item);
    }

    private async Task PopulateSiteIconAsync(DiagnosticServiceItem item)
    {
        string? iconUri = await FaviconService.GetOrFetchIconUriAsync(item.Domain).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(iconUri))
        {
            RunOnUi(() =>
            {
                item.IconPath = iconUri;
                item.VectorType = "Image";
            });
        }
    }

    [RelayCommand]
    private async Task AddQuickPresetAsync(QuickPresetSiteItem? preset)
    {
        if (preset == null || !preset.IsAvailable)
        {
            return;
        }

        if (DiagnosticServices.Any(s => s.Domain.Equals(preset.Domain, StringComparison.OrdinalIgnoreCase)))
        {
            preset.IsAvailable = false;
            return;
        }

        preset.IsAvailable = false;
        var item = new DiagnosticServiceItem
        {
            Id = preset.Key,
            Name = preset.Domain,
            Domain = preset.Domain,
            IconPath = preset.IconPath,
            VectorType = "Image",
            IsCustom = true,
            PresetKey = preset.Key,
            StatusText = "Ожидание",
            LatencyText = "Подключение...",
            IsReachable = true
        };

        DiagnosticServices.Add(item);
        OnPropertyChanged(nameof(DiagnosticsSummaryText));
        RecordAction($"Добавлен сайт в диагностику: {preset.Domain}", persistImmediately: true);
        await CheckServiceAsync(item);
    }

    [RelayCommand]
    private void RemoveDiagnosticSite(DiagnosticServiceItem? item)
    {
        if (item == null || !item.IsCustom)
        {
            return;
        }

        DiagnosticServices.Remove(item);
        if (!string.IsNullOrEmpty(item.PresetKey))
        {
            QuickPresetSiteItem? preset = QuickPresetSites.FirstOrDefault(p => p.Key == item.PresetKey);
            if (preset != null)
            {
                preset.IsAvailable = true;
            }
        }
        OnPropertyChanged(nameof(DiagnosticsSummaryText));
        RecordAction($"Удалён сайт из диагностики: {item.Domain}", persistImmediately: true);
    }

    // =====================================================================
    // Telegram Proxy Commands
    // =====================================================================
    private TgProxyConfig BuildCurrentTgProxyConfig() => new()
    {
        Host = TgHost,
        Port = TgPort,
        Secret = TgSecret,
        DcIps = TgDcIps,
        PoolSize = TgPoolSize,
        BufferKb = TgBufferKb,
        CfProxyFallback = TgCfProxyFallback,
        CfDomains = TgCfDomains,
        WorkerDomains = TgWorkerDomains,
        FakeTlsDomain = TgFakeTlsDomain,
        ForceTestDc = TgForceTestDc,
        ProxyProtocol = TgProxyProtocol,
        NoSecure = TgNoSecure,
        NoDirect = TgNoDirect
    };

    public void RefreshTgProxyStats() => _ = RefreshTgProxyStatsAsync();

    public async Task RefreshTgProxyStatsAsync()
    {
        if (_isRefreshingTgStats)
        {
            return;
        }
        _isRefreshingTgStats = true;
        try
        {
            var (reachable, stats, _) = await TgProxyDaemonClient.QueryStatsAsync();
            bool running = reachable && stats.IsRunning;

            (long nextSeq, List<(LogLevel Level, string Message)> logs) = reachable
                ? await TgProxyDaemonClient.PullLogsAsync(_lastTgDaemonLogSeq)
                : (_lastTgDaemonLogSeq, new List<(LogLevel, string)>());

            RunOnUi(() =>
            {
                IsTgProxyRunning = running;
                TgProxyConnectionsText = L(
                    $"{stats.ConnectionsActive} акт. / {stats.ConnectionsTotal} всего",
                    $"{stats.ConnectionsActive} active / {stats.ConnectionsTotal} total");
                TgProxyTrafficText = $"{FormatHumanBytes(stats.BytesUp)} ↑ {FormatHumanBytes(stats.BytesDown)} ↓";

                if (nextSeq > _lastTgDaemonLogSeq)
                {
                    _lastTgDaemonLogSeq = nextSeq;
                    foreach (var entry in logs)
                    {
                        AppendLog("", entry.Message, entry.Level);
                    }
                }
            });
        }
        catch
        {
        }
        finally
        {
            _isRefreshingTgStats = false;
        }
    }

    public void RefreshTgProxyConnectivity() => _ = RefreshTgProxyConnectivityAsync();

    public async Task RefreshTgProxyConnectivityAsync()
    {
        if (_isProbingTgConnectivity)
        {
            return;
        }
        _isProbingTgConnectivity = true;
        try
        {
            TgProxyConfig cfg = BuildCurrentTgProxyConfig();
            TgConnectivityProbe probe = await TgWsProxyService.ProbeConnectivityAsync(cfg).ConfigureAwait(false);

            RunOnUi(() =>
            {
                TgDcEndpoint = probe.DcEndpoint;
                TgDcPingMs = probe.DcReachable ? probe.DcPingMs : 9999;
                TgDcPingText = probe.DcReachable
                    ? L($"{probe.DcPingMs} мс", $"{probe.DcPingMs} ms")
                    : L("Таймаут", "Timeout");

                TgWsHostLabel = probe.WsHost;
                if (probe.WsReachable)
                {
                    TgWsSeverity = 0;
                    TgWsStatusText = L($"Доступен · {probe.WsPingMs} мс", $"Online · {probe.WsPingMs} ms");
                }
                else if (TgCfProxyFallback)
                {
                    TgWsSeverity = 1;
                    TgWsStatusText = L("Блок · CF fallback", "Blocked · CF fallback");
                }
                else
                {
                    TgWsSeverity = 2;
                    TgWsStatusText = L("Недоступен", "Offline");
                }
            });
        }
        catch
        {
        }
        finally
        {
            _isProbingTgConnectivity = false;
        }
    }

    [RelayCommand]
    private Task StartTgProxyAsync() => StartTgProxyAsync(silentIfRunning: false);

    private async Task StartTgProxyAsync(bool silentIfRunning)
    {
        if (IsTgProxyBusy)
        {
            return;
        }

        IsTgProxyBusy = true;
        try
        {
            if (silentIfRunning)
            {
                var existing = await TgProxyDaemonClient.QueryStatsAsync(350);
                if (existing.Reachable && existing.Stats.IsRunning)
                {
                    await RefreshTgProxyStatsAsync();
                    IsTgBannerOpen = false;
                    return;
                }
            }

            _lastTgDaemonLogSeq = 0;
            var (ok, err) = await TgProxyDaemonClient.StartDaemonAsync(BuildCurrentTgProxyConfig());
            await RefreshTgProxyStatsAsync();

            if (!ok)
            {
                ShowTgBanner(err ?? L($"Не удалось запустить прокси на {TgProxyAddressText}", $"Failed to start proxy on {TgProxyAddressText}"), isError: true);
            }
            else
            {
                IsTgBannerOpen = false;
            }
        }
        finally
        {
            IsTgProxyBusy = false;
        }
    }

    [RelayCommand]
    private async Task StopTgProxyAsync()
    {
        if (IsTgProxyBusy)
        {
            return;
        }

        IsTgProxyBusy = true;
        try
        {
            await TgProxyDaemonClient.StopDaemonAsync();
            await RefreshTgProxyStatsAsync();
            IsTgBannerOpen = false;
            AppendLog("", "Telegram прокси остановлен", LogLevel.Info);
        }
        finally
        {
            IsTgProxyBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestartTgProxyAsync()
    {
        if (IsTgProxyBusy)
        {
            return;
        }

        IsTgProxyBusy = true;
        try
        {
            _lastTgDaemonLogSeq = 0;
            var (ok, err) = await TgProxyDaemonClient.RestartDaemonAsync(BuildCurrentTgProxyConfig());
            await RefreshTgProxyStatsAsync();
            if (!ok)
            {
                ShowTgBanner(err ?? L($"Ошибка перезапуска на {TgProxyAddressText}", $"Restart error on {TgProxyAddressText}"), isError: true);
            }
            else
            {
                IsTgBannerOpen = false;
                AppendLog("", $"Telegram прокси перезапущен ({TgProxyAddressText})", LogLevel.Success);
            }
        }
        finally
        {
            IsTgProxyBusy = false;
        }
    }

    public async Task ApplyTgSettingsIfRunningAsync()
    {
        SettingsService.Save(this);
        if (IsTgProxyRunning)
        {
            await RestartTgProxyAsync();
        }
    }

    [RelayCommand]
    private void CopyTgLink()
    {
        bool copied = CopyTextToClipboard(TgProxyLink);
        if (copied)
        {
            ShowTgBanner(L("Ссылка быстрого подключения скопирована в буфер обмена", "Quick connection link copied to clipboard"));
        }
        else
        {
            ShowTgBanner(L("Не удалось записать ссылку в буфер обмена", "Failed to copy link to clipboard"), isError: true);
        }
    }

    public void NotifyTgOpenFailed()
    {
        ShowTgBanner(L("Не удалось открыть Telegram Desktop. Скопируйте ссылку и вставьте её в Telegram.", "Could not open Telegram Desktop. Copy the link and paste it into Telegram."), isError: true);
    }

    [RelayCommand]
    private async Task ResetTgSettingsAsync()
    {
        _isLoadingSettings = true;
        try
        {
            TgAutoStart = true;
            TgCfProxyFallback = true;
            TgPort = 1443;
            TgHost = "127.0.0.1";
            TgSecret = "fbe0ef2d648014f07fb6f0e41aa2ec03";
            TgDcIps = "2:149.154.167.220, 4:149.154.167.220";
            TgPoolSize = 4;
            TgBufferKb = 256;
            TgCfDomains = string.Empty;
            TgWorkerDomains = string.Empty;
            TgFakeTlsDomain = string.Empty;
            TgForceTestDc = false;
            TgProxyProtocol = false;
            TgNoSecure = false;
            TgNoDirect = false;
        }
        finally
        {
            _isLoadingSettings = false;
            SettingsService.Save(this);
        }

        if (IsTgProxyRunning)
        {
            await RestartTgProxyAsync();
        }

        ShowTgBanner("Настройки Telegram-прокси сброшены по умолчанию");
    }

    private static string FormatHumanBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} Б";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} КБ";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} МБ";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} ГБ";
    }

    // =====================================================================
    // DNS Commands
    // =====================================================================
    public async Task RefreshDnsStatusAndPingAsync(bool refreshAdapterInfo = true)
    {
        if (refreshAdapterInfo)
        {
            DnsStatusInfo info = await DnsService.GetActiveDnsInfoAsync();
            foreach (DnsPresetItem item in DnsPresets)
            {
                item.IsActive = string.Equals(item.Id, info.PresetId, StringComparison.OrdinalIgnoreCase);
            }
            CurrentDnsName = info.DisplayName;
            CurrentDnsSubtitle = info.AdapterName;
        }

        await RefreshDnsPingOnlyAsync();
    }

    public async Task RefreshDnsPingOnlyAsync()
    {
        if (_isDnsPingRefreshing)
        {
            return;
        }

        _isDnsPingRefreshing = true;
        try
        {
            Task<(string Text, int PingMs)>[] pingTasks = DnsPresets
                .Select(p => DnsService.MeasureDnsPingWithMsAsync(p.PrimaryIp))
                .ToArray();
            (string Text, int PingMs)[] results = await Task.WhenAll(pingTasks);
            for (int i = 0; i < DnsPresets.Count; i++)
            {
                DnsPresets[i].PingText = results[i].Text;
                DnsPresets[i].PingMs = results[i].PingMs;
            }
            if (!_dnsPingSavedOnce)
            {
                _dnsPingSavedOnce = true;
                SettingsService.Save(this);
            }
        }
        finally
        {
            _isDnsPingRefreshing = false;
        }
    }

    [RelayCommand]
    private async Task ApplyDnsPresetAsync(DnsPresetItem? preset)
    {
        if (preset == null)
        {
            return;
        }

        (bool ok, string adapter, string? err) = await DnsService.ApplyDnsAsync(preset.PrimaryIp, preset.SecondaryIp);
        if (!ok)
        {
            AppendLog("", $"Не удалось изменить DNS на {adapter}: {err}", LogLevel.Error);
            ShowDnsBanner($"Ошибка применения DNS: {err}");
            return;
        }

        foreach (DnsPresetItem item in DnsPresets)
        {
            item.IsActive = item.Id == preset.Id;
        }

        CurrentDnsName = preset.Name;
        CurrentDnsSubtitle = adapter;
        LastAppliedDnsAdapter = adapter;
        LastDnsAppliedUtc = DateTime.UtcNow.ToString("O");
        IsDnsBannerOpen = false;
        RecordAction($"Применён DNS: {preset.Name} ({adapter})", persistImmediately: true);
        AppendLog("", $"DNS ({adapter}) изменён на {preset.Name}: {preset.EndpointsText}", LogLevel.Success);
    }

    [RelayCommand]
    private async Task FlushDnsAsync()
    {
        bool ok = await DnsService.FlushDnsAsync();
        AppendLog("", ok ? "Системный кэш DNS очищен" : "Не удалось очистить кэш DNS", ok ? LogLevel.Info : LogLevel.Warning);
    }

    [RelayCommand]
    private async Task ResetDnsToDhcpAsync()
    {
        (bool ok, string adapter, string? err) = await DnsService.ResetToDhcpAsync();
        if (!ok)
        {
            AppendLog("", $"Ошибка сброса DNS на DHCP ({adapter}): {err}", LogLevel.Error);
            ShowDnsBanner($"Ошибка сброса DNS: {err}");
            return;
        }

        foreach (DnsPresetItem item in DnsPresets)
        {
            item.IsActive = false;
        }

        CurrentDnsName = "По умолчанию";
        CurrentDnsSubtitle = adapter;
        LastAppliedDnsAdapter = adapter;
        LastDnsAppliedUtc = DateTime.UtcNow.ToString("O");
        IsDnsBannerOpen = false;
        RecordAction($"Сброшен DNS на DHCP ({adapter})", persistImmediately: true);
        AppendLog("", $"DNS ({adapter}) сброшен на DHCP по умолчанию", LogLevel.Info);
    }

    private void RunOnUi(Action action)
    {
        DispatcherQueue? dq = _uiDispatcher ?? App.MainWindow?.DispatcherQueue;
        if (dq == null || dq.HasThreadAccess)
        {
            action();
            return;
        }

        dq.TryEnqueue(() => action());
    }

    // =====================================================================
    // Hosts Commands
    // =====================================================================
    public void LoadHostsFromSystem(bool force = false)
    {
        if (!force && (_pendingHostsSnapshot != null || HostsHasUnsavedChanges))
        {
            return;
        }

        HostsService.HostsReadResult res = HostsService.ReadHosts();
        string normalizedDisk = HostsService.NormalizeLineEndings(res.Content);
        if (!res.Success && !string.IsNullOrWhiteSpace(_lastLoadedHostsText))
        {
            return;
        }

        _lastLoadedHostsText = normalizedDisk;
        if (force || !string.Equals(HostsService.NormalizeLineEndings(HostsText), normalizedDisk, StringComparison.Ordinal))
        {
            SetHostsTextSilently(res.Content);
        }
        HostsSaveStatusText = "Автосохранение · 2 с";
    }

    private void SetHostsTextSilently(string content)
    {
        _pendingHostsSnapshot = null;
        try { _hostsSaveCts?.Cancel(); } catch { }

        _isSuppressingHostsAutoSave = true;
        try
        {
            HostsText = content;
        }
        finally
        {
            _isSuppressingHostsAutoSave = false;
        }
    }

    partial void OnHostsTextChanged(string value)
    {
        if (_isLoadingSettings || _isSuppressingHostsAutoSave)
        {
            return;
        }

        string normalized = HostsService.NormalizeLineEndings(value);
        if (string.Equals(normalized, _lastLoadedHostsText, StringComparison.Ordinal))
        {
            _pendingHostsSnapshot = null;
            try { _hostsSaveCts?.Cancel(); } catch { }
            HostsSaveStatusText = "Автосохранение · 2 с";
            return;
        }

        _pendingHostsSnapshot = normalized;
        _hostsSaveCts?.Cancel();
        _hostsSaveCts?.Dispose();
        _hostsSaveCts = new CancellationTokenSource();
        CancellationToken ct = _hostsSaveCts.Token;
        HostsSaveStatusText = "Автосохранение через 2 с...";

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(AutoSaveDebounceMs, ct);
                HostsService.HostsWriteResult res = await HostsService.SaveHostsAsync(normalized, allowElevationPrompt: false);
                RunOnUi(() =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    if (res.Success)
                    {
                        _lastLoadedHostsText = normalized;
                        _pendingHostsSnapshot = null;
                        IsHostsBannerOpen = false;
                        LastHostsSavedUtc = DateTime.UtcNow.ToString("O");
                        LastHostsSnapshot = normalized;
                        HostsSaveStatusText = $"Сохранено · {DateTime.Now:HH:mm:ss}";
                        RecordAction("Автосохранение hosts", persistImmediately: true);
                    }
                    else
                    {
                        _pendingHostsSnapshot = normalized;
                        HostsSaveStatusText = "Не сохранено (нет прав)";
                        ShowHostsBanner($"Не удалось сохранить hosts: {res.Error}", isError: true);
                    }
                });
            }
            catch
            {
            }
        }, ct);
    }

    [RelayCommand]
    private void OpenHostsFolder()
    {
        string hostsPath = HostsService.HostsFilePath;
        try
        {
            if (System.IO.File.Exists(hostsPath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "explorer.exe", $"/select,\"{hostsPath}\"")
                {
                    UseShellExecute = true
                });
                return;
            }

            string? dir = System.IO.Path.GetDirectoryName(hostsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"")
                {
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            ShowHostsBanner($"Не удалось открыть Проводник: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private void CleanHostsDuplicates()
    {
        string[] lines = (HostsText ?? string.Empty).Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        bool prevEmpty = false;

        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                if (!prevEmpty)
                {
                    result.Add(string.Empty);
                    prevEmpty = true;
                }
                continue;
            }

            prevEmpty = false;
            if (trimmed.StartsWith('#') || seen.Add(trimmed))
            {
                result.Add(line);
            }
        }

        HostsText = string.Join(Environment.NewLine, result);
        IsHostsBannerOpen = false;
    }

    [RelayCommand]
    private async Task ResetHostsDefaultAsync()
    {
        SetHostsTextSilently(HostsService.DefaultWindowsHosts);
        HostsService.HostsWriteResult res = await HostsService.SaveHostsAsync(HostsText, allowElevationPrompt: true);
        if (res.Success)
        {
            _lastLoadedHostsText = HostsService.NormalizeLineEndings(HostsText);
            LastHostsSavedUtc = DateTime.UtcNow.ToString("O");
            LastHostsSnapshot = _lastLoadedHostsText;
            IsHostsBannerOpen = false;
            RecordAction("Сброс hosts на стандартный", persistImmediately: true);
        }
        else
        {
            ShowHostsBanner($"Сброшено в редакторе (сохранение требует прав администратора: {res.Error})", isError: true);
        }
    }

    // =====================================================================
    // Updates Commands
    // =====================================================================
    [RelayCommand]
    private async Task CheckAllUpdatesAsync()
    {
        if (IsAnyUpdateChecking)
        {
            return;
        }

        IsCheckingUpdates = true;
        UpdatesHeroTitle = "Проверка наличия обновлений...";
        FlowsealUpdateStatus = "Проверка обновлений...";
        CoreUpdateStatus = "Проверка обновлений...";
        TgProxyUpdateStatus = "Проверка обновлений...";
        AppUpdateStatus = "Проверка обновлений...";

        try
        {
            Task<UpdateCheckOutcome> tFlowseal = UpdatesService.CheckFlowsealAsync(InstalledFlowsealVersion);
            Task<UpdateCheckOutcome> tCore = UpdatesService.CheckCoreAsync(_winwsService.IsCurrentEngineV2());
            Task<UpdateCheckOutcome> tTg = UpdatesService.CheckTgProxyAsync(InstalledTgProxyVersion);
            Task<UpdateCheckOutcome> tApp = UpdatesService.CheckAppUpdateAsync();
            await Task.WhenAll(tFlowseal, tCore, tTg, tApp, Task.Delay(5000));

            ApplyUpdateOutcome("flowseal", tFlowseal.Result);
            ApplyUpdateOutcome("core", tCore.Result);
            ApplyUpdateOutcome("tg", tTg.Result);
            ApplyUpdateOutcome("app", tApp.Result);

            if (AutoInstallUpdates && tFlowseal.Result.HasUpdate)
            {
                FlowsealUpdateStatus = $"Установка обновления {tFlowseal.Result.LatestVersion}...";
                (bool ok, string? newVer, string msg) = await UpdatesService.UpdateFlowsealAsync(
                    _winwsService,
                    (m, l) => RunOnUi(() => AppendLog("", m, l)));
                if (ok && !string.IsNullOrEmpty(newVer))
                {
                    InstalledFlowsealVersion = newVer;
                    SettingsService.Save(this);
                    ReloadStrategiesAndRestartIfRunning();
                    FlowsealUpdateStatus = LocalizeUpdateStatus($"Обновлено до {newVer}");
                    FlowsealActionButtonText = L("Проверить", "Check");
                    _latestUpdates["flowseal"] = new UpdateCheckOutcome(true, false, newVer, newVer, FlowsealUpdateStatus, null);
                }
                else
                {
                    FlowsealUpdateStatus = msg;
                }
            }

            AppendLog("", "Проверка обновлений компонентов завершена", LogLevel.Success);
        }
        finally
        {
            IsCheckingUpdates = false;
            RefreshUpdateHeroAfterCheck();
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CheckSingleUpdateAsync(string? target)
    {
        switch (target)
        {
            case "flowseal":
                if (!CanCheckFlowseal) return;
                IsCheckingFlowseal = true;
                try
                {
                    if (_latestUpdates.TryGetValue("flowseal", out UpdateCheckOutcome pending) && pending.HasUpdate)
                    {
                        FlowsealUpdateStatus = $"Загрузка и применение {pending.LatestVersion}...";
                        RefreshUpdateHeroStatus();
                        (bool ok, string? newVer, string msg) = await UpdatesService.UpdateFlowsealAsync(
                            _winwsService,
                            (m, l) => RunOnUi(() => AppendLog("", m, l)));
                        if (ok && !string.IsNullOrEmpty(newVer))
                        {
                            InstalledFlowsealVersion = newVer;
                            SettingsService.Save(this);
                            ReloadStrategiesAndRestartIfRunning();
                            FlowsealUpdateStatus = LocalizeUpdateStatus($"Обновлено до {newVer}");
                            FlowsealActionButtonText = L("Проверить", "Check");
                            _latestUpdates["flowseal"] = new UpdateCheckOutcome(true, false, newVer, newVer, FlowsealUpdateStatus, null);
                        }
                        else
                        {
                            FlowsealUpdateStatus = msg;
                        }
                        break;
                    }

                    FlowsealUpdateStatus = "Проверка наличия обновлений...";
                    RefreshUpdateHeroStatus();
                    UpdateCheckOutcome res = await UpdatesService.CheckFlowsealAsync(InstalledFlowsealVersion);
                    ApplyUpdateOutcome("flowseal", res);
                    if (AutoInstallUpdates && res.HasUpdate)
                    {
                        FlowsealUpdateStatus = $"Установка {res.LatestVersion}...";
                        (bool ok, string? newVer, _) = await UpdatesService.UpdateFlowsealAsync(
                            _winwsService,
                            (m, l) => RunOnUi(() => AppendLog("", m, l)));
                        if (ok && !string.IsNullOrEmpty(newVer))
                        {
                            InstalledFlowsealVersion = newVer;
                            SettingsService.Save(this);
                            ReloadStrategiesAndRestartIfRunning();
                            FlowsealUpdateStatus = LocalizeUpdateStatus($"Обновлено до {newVer}");
                            FlowsealActionButtonText = L("Проверить", "Check");
                            _latestUpdates["flowseal"] = new UpdateCheckOutcome(true, false, newVer, newVer, FlowsealUpdateStatus, null);
                        }
                    }
                }
                finally
                {
                    IsCheckingFlowseal = false;
                }
                break;

            case "core":
                if (!CanCheckCore) return;
                IsCheckingCore = true;
                try
                {
                    if (_latestUpdates.TryGetValue("core", out UpdateCheckOutcome pendingCore) &&
                        pendingCore.HasUpdate && !string.IsNullOrEmpty(pendingCore.ReleaseUrl))
                    {
                        OpenUrlExternal(pendingCore.ReleaseUrl);
                        break;
                    }
                    CoreUpdateStatus = "Проверка наличия обновлений...";
                    RefreshUpdateHeroStatus();
                    UpdateCheckOutcome res = await UpdatesService.CheckCoreAsync(_winwsService.IsCurrentEngineV2());
                    ApplyUpdateOutcome("core", res);
                }
                finally
                {
                    IsCheckingCore = false;
                }
                break;

            case "tg":
                if (!CanCheckTgProxy) return;
                IsCheckingTgProxy = true;
                try
                {
                    if (_latestUpdates.TryGetValue("tg", out UpdateCheckOutcome pendingTg) &&
                        pendingTg.HasUpdate && !string.IsNullOrEmpty(pendingTg.ReleaseUrl))
                    {
                        OpenUrlExternal(pendingTg.ReleaseUrl);
                        break;
                    }
                    TgProxyUpdateStatus = "Проверка наличия обновлений...";
                    RefreshUpdateHeroStatus();
                    UpdateCheckOutcome res = await UpdatesService.CheckTgProxyAsync(InstalledTgProxyVersion);
                    ApplyUpdateOutcome("tg", res);
                }
                finally
                {
                    IsCheckingTgProxy = false;
                }
                break;

            case "app":
                if (!CanCheckApp) return;
                IsCheckingApp = true;
                try
                {
                    if (_latestUpdates.TryGetValue("app", out UpdateCheckOutcome pendingApp) &&
                        pendingApp.HasUpdate && !string.IsNullOrEmpty(pendingApp.ReleaseUrl))
                    {
                        OpenUrlExternal(pendingApp.ReleaseUrl);
                        break;
                    }
                    AppUpdateStatus = "Проверка наличия обновлений...";
                    RefreshUpdateHeroStatus();
                    UpdateCheckOutcome res = await UpdatesService.CheckAppUpdateAsync();
                    ApplyUpdateOutcome("app", res);
                }
                finally
                {
                    IsCheckingApp = false;
                }
                break;
        }

        RefreshUpdateHeroStatus();
    }

    private void ApplyUpdateOutcome(string key, UpdateCheckOutcome outcome)
    {
        _latestUpdates[key] = outcome;
        string checkLabel = L("Проверить", "Check");
        switch (key)
        {
            case "flowseal":
                FlowsealUpdateStatus = LocalizeUpdateStatus(outcome.StatusText);
                FlowsealActionButtonText = outcome.HasUpdate ? L("Обновить", "Update") : checkLabel;
                break;
            case "core":
                CoreUpdateStatus = LocalizeUpdateStatus(outcome.StatusText);
                CoreActionButtonText = outcome.HasUpdate ? L("Скачать", "Download") : checkLabel;
                break;
            case "tg":
                TgProxyUpdateStatus = LocalizeUpdateStatus(outcome.StatusText);
                TgProxyActionButtonText = outcome.HasUpdate ? L("Скачать", "Download") : checkLabel;
                break;
            case "app":
                AppUpdateStatus = LocalizeUpdateStatus(outcome.StatusText);
                AppActionButtonText = outcome.HasUpdate ? L("Скачать", "Download") : checkLabel;
                break;
        }
    }

    private string LocalizeUpdateStatus(string status)
    {
        if (!IsEnglish || string.IsNullOrEmpty(status))
        {
            return status;
        }

        if (status.StartsWith("Установлена последняя версия ", StringComparison.Ordinal))
            return "Up to date " + status["Установлена последняя версия ".Length..];
        if (status.StartsWith("Доступна новая версия Zapret FK ", StringComparison.Ordinal))
            return "New Zapret FK version available: " + status["Доступна новая версия Zapret FK ".Length..];
        if (status.StartsWith("Доступна версия ядра ", StringComparison.Ordinal))
            return status.Replace("Доступна версия ядра ", "Engine update available: ").Replace("текущая ", "current ");
        if (status.StartsWith("Доступно обновление протокола ", StringComparison.Ordinal))
            return status.Replace("Доступно обновление протокола ", "Protocol update available: ").Replace("текущая ", "current ");
        if (status.StartsWith("Доступно обновление ", StringComparison.Ordinal))
            return status.Replace("Доступно обновление ", "Update available: ").Replace("текущая ", "current ");
        if (status.StartsWith("Обновлено до ", StringComparison.Ordinal))
            return "Updated to " + status["Обновлено до ".Length..].Replace(" стратегий)", " strategies)");
        if (status.StartsWith("Релизы в ", StringComparison.Ordinal))
            return status.Replace("Релизы в ", "No releases published in ").Replace(" пока не опубликованы", " yet").Replace(" не опубликованы", " yet");
        if (status.StartsWith("Ошибка проверки ", StringComparison.Ordinal))
            return status.Replace("Ошибка проверки ", "Check failed for ");
        if (status.StartsWith("Не удалось проверить ", StringComparison.Ordinal))
            return status.Replace("Не удалось проверить ", "Failed to check ").Replace("(проверьте сеть)", "(check network)");
        if (status.StartsWith("Не удалось связаться с ", StringComparison.Ordinal))
            return status.Replace("Не удалось связаться с ", "Could not reach ");
        return status;
    }

    private void ReloadStrategiesAndRestartIfRunning()
    {
        Dictionary<string, string> loaded = _winwsService.LoadStrategies();
        if (loaded.Count > 0)
        {
            string prev = CurrentStrategy;
            StrategyPresets.Clear();
            foreach (string key in loaded.Keys)
            {
                StrategyPresets.Add(key);
            }
            if (StrategyPresets.Contains(prev))
            {
                CurrentStrategy = prev;
            }
        }
        if (IsZapretRunning && !IsForeignZapretBannerVisible)
        {
            _ = RestartZapretWithCurrentSettingsAsync();
        }
    }

    private static void OpenUrlExternal(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void RefreshUpdateHeroStatus()
    {
        if (IsAnyUpdateChecking)
        {
            IsAllUpdatesVerifiedUpToDate = false;
            if (IsCheckingUpdates)
            {
                UpdatesHeroTitle = L("Проверка наличия обновлений...", "Checking for updates...");
                return;
            }

            var activeComponents = new List<string>(4);
            if (IsCheckingFlowseal) activeComponents.Add(L("Основной Zapret", "Core Zapret"));
            if (IsCheckingCore) activeComponents.Add(L("Ядро Zapret", "Zapret Engine"));
            if (IsCheckingTgProxy) activeComponents.Add(L("Telegram Прокси", "Telegram Proxy"));
            if (IsCheckingApp) activeComponents.Add("Zapret FK");

            UpdatesHeroTitle = activeComponents.Count > 0
                ? L($"Проверка обновления: {string.Join(", ", activeComponents)}...", $"Checking update: {string.Join(", ", activeComponents)}...")
                : L("Проверка наличия обновлений...", "Checking for updates...");
            return;
        }

        UpdatesLastCheckText = L($"Время последней проверки: сегодня, {DateTime.Now:HH:mm}", $"Last checked: today, {DateTime.Now:HH:mm}");
        bool anyAvailable = _latestUpdates.Values.Any(v => v.HasUpdate);
        bool anyFailed = _latestUpdates.Values.Any(v => !v.Success);

        if (anyAvailable)
        {
            IsAllUpdatesVerifiedUpToDate = false;
            UpdatesHeroTitle = L("Доступны обновления компонентов", "Component updates available");
        }
        else if (anyFailed || _latestUpdates.Count < 4)
        {
            IsAllUpdatesVerifiedUpToDate = false;
            UpdatesHeroTitle = anyFailed
                ? L("Часть компонентов не удалось проверить", "Some components failed to check")
                : L("Проверка обновлений", "Check for updates");
        }
        else
        {
            IsAllUpdatesVerifiedUpToDate = true;
            UpdatesHeroTitle = L("У вас установлены все последние обновления", "You are up to date");
        }

        RefreshSidebarUpdateBanner();
    }

    private void RefreshSidebarUpdateBanner()
    {
        var availableParts = new List<string>(4);
        if (_latestUpdates.TryGetValue("flowseal", out UpdateCheckOutcome f) && f.HasUpdate)
            availableParts.Add($"Flowseal {f.LatestVersion}");
        if (_latestUpdates.TryGetValue("core", out UpdateCheckOutcome c) && c.HasUpdate)
            availableParts.Add(L($"Ядро {c.LatestVersion}", $"Engine {c.LatestVersion}"));
        if (_latestUpdates.TryGetValue("tg", out UpdateCheckOutcome t) && t.HasUpdate)
            availableParts.Add($"TG {t.LatestVersion}");
        if (_latestUpdates.TryGetValue("app", out UpdateCheckOutcome a) && a.HasUpdate)
            availableParts.Add($"Zapret FK {a.LatestVersion}");

        if (availableParts.Count > 0)
        {
            SidebarUpdateBannerTitle = L("Доступно обновление", "Update available");
            SidebarUpdateBannerText = availableParts.Count == 1
                ? $"{availableParts[0]} · {L("Открыть", "Open")}"
                : L($"{availableParts.Count} комп. ({availableParts[0]}...)", $"{availableParts.Count} items ({availableParts[0]}...)");
            if (!_updateBannerDismissedThisSession)
            {
                IsSidebarUpdateBannerVisible = true;
            }
        }
        else
        {
            IsSidebarUpdateBannerVisible = false;
        }
    }

    [RelayCommand]
    private void OpenUpdatesSection()
    {
        Views.MainPage.RequestSectionNavigation("Обновления");
    }

    [RelayCommand]
    private void DismissSidebarUpdateBanner()
    {
        _updateBannerDismissedThisSession = true;
        IsSidebarUpdateBannerVisible = false;
    }

    private void RefreshUpdateHeroAfterCheck() => RefreshUpdateHeroStatus();

    // =====================================================================
    // Helpers
    // =====================================================================
    private string _lastLogMessage = string.Empty;
    private long _lastLogTicks;
    private long _lastDoctorTriggerTicks;

    public void AppendLog(string tag, string message, LogLevel level = LogLevel.Info)
    {
        if (!EnableLogging || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        string clean = message.Trim();
        long now = Environment.TickCount64;

        // Automatic background self-heal trigger (matches 1.4.2 runSilentDoctor in main.js)
        if ((level == LogLevel.Error ||
             clean.Contains("WinDivert", StringComparison.OrdinalIgnoreCase) ||
             clean.Contains("same filter", StringComparison.OrdinalIgnoreCase) ||
             clean.Contains("EADDRINUSE", StringComparison.OrdinalIgnoreCase) ||
             clean.Contains("1443", StringComparison.OrdinalIgnoreCase) && level == LogLevel.Warning ||
             clean.Contains("код:", StringComparison.OrdinalIgnoreCase)) &&
            now - _lastDoctorTriggerTicks > 6000)
        {
            _lastDoctorTriggerTicks = now;
            _ = Task.Run(async () =>
            {
                await Task.Delay(500).ConfigureAwait(false);
                await _winwsService.RunSilentDoctorAsync(DisableQuic, (msg, lvl) => RunOnUi(() => AppendLog("", msg, lvl))).ConfigureAwait(false);
            });
        }

        if (string.Equals(clean, _lastLogMessage, StringComparison.Ordinal) && now - _lastLogTicks < 3000)
        {
            return;
        }
        _lastLogMessage = clean;
        _lastLogTicks = now;

        LogItems.Add(new LogEntry
        {
            Timestamp = $"[{DateTime.Now:HH:mm:ss}]",
            Tag = tag,
            Message = clean,
            Level = level
        });

        while (LogItems.Count > 150)
        {
            LogItems.RemoveAt(0);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    public static bool CopyTextToClipboard(string text)
    {
        string value = text ?? string.Empty;
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(value);
            Clipboard.SetContent(pkg);
            Clipboard.Flush();
            return true;
        }
        catch
        {
        }

        // Win32 fallback for elevated desktop sessions where WinRT Clipboard.SetContent fails
        const uint CF_UNICODETEXT = 13;
        try
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    EmptyClipboard();
                    IntPtr hGlobal = Marshal.StringToHGlobalUni(value);
                    if (SetClipboardData(CF_UNICODETEXT, hGlobal) != IntPtr.Zero)
                    {
                        return true;
                    }
                    Marshal.FreeHGlobal(hGlobal);
                }
                finally
                {
                    CloseClipboard();
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private void ShowTgBanner(string message, bool isError = false)
    {
        IsTgBannerError = isError;
        TgBannerMessage = message;
        IsTgBannerOpen = true;
    }

    private void ShowDnsBanner(string message)
    {
        DnsBannerMessage = message;
        IsDnsBannerOpen = true;
    }

    private void ShowHostsBanner(string message, bool isError = false)
    {
        IsHostsBannerError = isError;
        HostsBannerMessage = message;
        IsHostsBannerOpen = true;
    }
}
