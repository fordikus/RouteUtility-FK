using System;
using ZapretFK.Services;

namespace ZapretFK.ViewModels;

public partial class MainViewModel
{
    public string L(string ru, string en) => IsEnglish ? en : ru;

    // Sidebar
    public string LTogglePaneTooltip => L("Свернуть или развернуть меню", "Collapse or expand navigation menu");
    public string LForeignTitle => L("Сторонний Zapret", "External Zapret");
    public string LForeignDesc => L("Управление WinDivert занято другой копией", "WinDivert is used by another instance");
    public string LForeignTakeoverBtn => L("Взять управление", "Take control");
    public string LForeignCompactTooltip => L("Сторонний Zapret — нажмите, чтобы перехватить управление", "External Zapret — click to take control");
    public string LVpnTitle => L("Включён VPN", "VPN Active");
    public string LVpnDesc => L("Может мешать работе Zapret", "May interfere with Zapret");
    public string LVpnTurnOffBtn => L("Выкл. VPN", "Turn off VPN");
    public string LVpnCompactTooltip => L("Включён VPN — нажмите, чтобы выключить", "VPN active — click to turn off");
    public string LFixConflictBtn => L("Исправить", "Fix");
    public string LDismissTooltip => L("Скрыть", "Dismiss");

    // Home
    public string LPadlockTooltip => L("Нажмите для запуска / остановки Zapret", "Click to start / stop Zapret");
    public string LCurrentStrategyLabel => L("Текущая стратегия:", "Current strategy:");
    public string LRestartBtn => L("Перезапустить", "Restart");
    public string LDeleteServicesBtn => L("Удалить службы", "Remove services");
    public string LStatusServiceTile => L("Сервис запрет", "Zapret service");
    public string LStatusDriverTile => L("Драйвер WinDivert", "WinDivert driver");
    public string LStatusProcessTile => L("Процесс winws", "winws process");
    public string LStatusAdminTile => L("Права администратора", "Admin rights");
    public string LDpiStrategyTitle => L("Стратегия обхода DPI", "DPI bypass strategy");
    public string LAutoModeQuick => L("Быстрый", "Quick");
    public string LAutoModeQuickTooltip => L("Быстрая проверка 8 основных стратегий для Discord и YouTube", "Quick test of 8 core strategies for Discord & YouTube");
    public string LAutoModeFull => L("Полный", "Full");
    public string LAutoModeFullTooltip => L("Полный тест всех 22 стратегий + проверка DPI TCP 16–20 КБ", "Full benchmark of all 22 strategies + DPI TCP 16–20 KB probe");
    public string LFiltersTitle => L("Фильтры", "Filters");
    public string LGameFilterLabel => L("Игровой фильтр", "Game filter");
    public string LFilterOff => L("Отключен", "Off");
    public string LFilterTcpUdp => L("TCP и UDP", "TCP & UDP");
    public string LIpSetFilterLabel => L("IPSet фильтр", "IPSet filter");
    public string LIpSetLoaded => L("Загруженный", "Loaded");
    public string LIpSetAll => L("Все IP", "All IPs");
    public string LUserListsTitle => L("Пользовательские списки", "Custom lists");
    public string LTabBypassDomains => L("Домены обхода", "Bypass domains");
    public string LTabExcludeDomains => L("Домены исключения", "Excluded domains");
    public string LTabExcludeIps => L("IP исключения", "Excluded IPs");
    public string LSearchDomainsPlaceholder => L("Поиск по списку (фильтрация доменов)...", "Search list (filter domains)...");
    public string LImportBtn => L("Импорт", "Import");
    public string LExportBtn => L("Экспорт", "Export");
    public string LResetBtn => L("Сброс", "Reset");
    public string LSortByDomainBtn => L("По доменам", "By domain");
    public string LAlphaFrom => L("А", "A");
    public string LAlphaTo => L("Я", "Z");
    public string LListEntriesLabel => L("Записей в списке:", "Entries:");
    public string LListFooterHint => L("Каждая строка — отдельный домен или IP", "One domain or IP per line");
    public string LLogTitle => L("Журнал работы", "Activity log");
    public string LCopyBtn => L("Копировать", "Copy");
    public string LClearBtn => L("Очистить", "Clear");

    // Diagnostics
    public string LDiagTitle => L("Диагностика сети и блокировок", "Network & Block Diagnostics");
    public string LDiagSubtitle => L("Автоматический мониторинг задержки RTT и доступности в реальном времени", "Real-time automatic RTT latency and availability monitoring");
    public string LRestartInternetTooltip => L("Отключить и заново включить активный сетевой адаптер + сбросить кэш DNS", "Disable & re-enable the active network adapter + flush DNS cache");
    public string LCustomSitesTitle => L("Свои сайты", "Custom sites");
    public string LCustomSitesHint => L("Проверка идёт через тот же обход, что и для основных узлов.", "Probed through the same DPI bypass as core services.");
    public string LCustomSitePlaceholder => L("example.com или https://example.com/page", "example.com or https://example.com/page");
    public string LAddBtn => L("Добавить", "Add");
    public string LQuickSelectLabel => L("Быстрый выбор:", "Quick add:");
    public string LDnsPurityTitle => L("Чистота DNS", "DNS Purity");
    public string LPacketLossTitle => L("Потеря пакетов (Packet Loss)", "Packet Loss");

    // Telegram Proxy
    public string LTgHeaderTitle => L("Telegram-прокси", "Telegram Proxy");
    public string LTgHeaderSubtitle => L("Встроенный клиентский MTProto WebSocket прокси", "Built-in client MTProto WebSocket proxy");
    public string LTgSettingsBtn => L("Настройки", "Settings");
    public string LTgDescription => L(
        "Встроенный MTProto-прокси: Telegram Desktop подключается к 127.0.0.1, а трафик идёт через WebSocket к серверам Telegram.",
        "Built-in MTProto proxy: Telegram Desktop connects to 127.0.0.1 while traffic tunnels via WebSocket to Telegram servers.");
    public string LTgTileService => L("Служба", "Service");
    public string LTgTileAddress => L("Адрес и порт", "Address & port");
    public string LTgTileConnections => L("Соединения", "Connections");
    public string LTgTileTraffic => L("Трафик сессии", "Session traffic");
    public string LTgQuickLinkLabel => L("Ссылка быстрого подключения в Telegram:", "Quick connection link for Telegram:");
    public string LTgStartBtn => L("Запустить", "Start");
    public string LTgStopBtn => L("Остановить", "Stop");
    public string LTgRestartBtn => L("Перезапустить", "Restart");
    public string LTgCopyLinkBtn => L("Скопировать ссылку", "Copy link");
    public string LTgOpenTelegramBtn => L("Открыть в Telegram", "Open in Telegram");
    public string LTgConnCardTitle => L("Связь с Telegram", "Telegram Link");
    public string LTgDcLabel => L("Telegram DC", "Telegram DC");
    public string LTgWsLabel => L("WS-шлюз", "WS gateway");
    public string LTgRouteLabel => L("Маршрут", "Route");
    public string LTgQuickCardTitle => L("Быстрые опции", "Quick Options");
    public string LTgAutoStartShort => L("Автозапуск прокси", "Proxy autostart");
    public string LTgAutoStartHint => L("При запуске приложения", "On app startup");
    public string LTgCfFallbackShort => L("CF-прокси fallback", "CF proxy fallback");
    public string LTgCfFallbackHint => L("Запасной маршрут через CF", "Backup route via CF");
    public string LTgOnlyCfShort => L("Только через CF", "CF only");
    public string LTgOnlyCfHint => L("Без прямых подключений", "No direct DC");

    // DNS
    public string LDnsCurrentTitle => L("Текущая конфигурация DNS", "Current DNS Configuration");
    public string LDnsFlushBtn => L("Очистить кэш DNS", "Flush DNS cache");
    public string LDnsResetBtn => L("Вернуть по умолчанию", "Reset to default");
    public string LDnsDesc => L(
        "Мгновенное переключение безопасных DNS-серверов в Windows без фоновых процессов и нагрузки на память.",
        "Instant Windows DNS server switching without background services or memory overhead.");
    public string LDnsCurrentLabel => L("Текущий DNS:", "Active DNS:");
    public string LDnsRecommendedTitle => L("Рекомендуемые серверы", "Recommended Servers");
    public string LDnsLivePingLabel => L("Пинг в реальном времени", "Real-time ping");
    public string LDnsApplyBtn => L("Применить", "Apply");
    public string LDnsAppliedBtn => L("Применён", "Applied");
    public string LDnsYandexName => L("Яндекс", "Yandex");
    public string LDnsCloudflareDesc => L("Максимальная скорость, защита от слежки провайдера и обход цензуры.", "Maximum speed, ISP tracking protection, and censorship bypass.");
    public string LDnsGoogleDesc => L("Глобальная надежность и высочайшая доступность узлов Google.", "Global reliability and top availability from Google infrastructure.");
    public string LDnsYandexDesc => L("Быстрый российский DNS с серверами по всей РФ и защитой от вредоносных сайтов.", "Fast Russian DNS with edge nodes and protection against malicious sites.");
    public string LDnsQuad9Desc => L("Швейцарский фонд приватности, блокировка угроз безопасности и вирусов.", "Swiss privacy foundation blocking security threats and malware.");
    public string LDnsAdGuardDesc => L("Фильтрация рекламы, трекеров и вредоносных фишинговых сайтов.", "Blocks ads, trackers, and malicious phishing domains.");
    public string LDnsComssDesc => L("Оптимален для пользователей из РФ, помогает с заблокированными доменами.", "Optimized for Russian users, helps access blocked domains.");

    // Hosts
    public string LHostsTitle => L("Редактор системного hosts", "System hosts Editor");
    public string LHostsSubtitle => L("Прямое редактирование C:\\Windows\\System32\\drivers\\etc\\hosts", "Direct editing of C:\\Windows\\System32\\drivers\\etc\\hosts");
    public string LHostsOpenExplorerBtn => L("Открыть в Проводнике", "Open in Explorer");
    public string LHostsCleanDupesBtn => L("Очистить дубликаты", "Remove duplicates");
    public string LHostsResetBtn => L("Сброс на стандартный", "Reset to default");

    // Updates
    public string LUpdatesTitle => L("Центр обновления Zapret", "Zapret Update Center");
    public string LUpdatesCheckAllBtn => L("Проверить наличие обновлений", "Check for updates");
    public string LUpdatesComponentsHeader => L("Компоненты и модули", "Components & Modules");
    public string LUpdatesFlowsealTitle => L("Основной Zapret (Flowseal)", "Core Zapret (Flowseal)");
    public string LUpdatesCoreTitle => L("Ядро Zapret (winws / WinDivert)", "Zapret Engine (winws / WinDivert)");
    public string LUpdatesTgTitle => L("Telegram Прокси (TgWsProxy)", "Telegram Proxy (TgWsProxy)");
    public string LUpdatesAppTitle => L("Приложение Zapret FK", "Zapret FK App");
    public string LUpdatesOtherHeader => L("Другие параметры", "Other Options");
    public string LUpdatesAutoCheckTitle => L("Проверять обновления при запуске", "Check for updates on startup");
    public string LUpdatesAutoCheckDesc => L("Автоматически искать обновления компонентов и стратегий при открытии программы", "Automatically check components and strategies when opening the app");
    public string LUpdatesAutoInstallTitle => L("Автоматическая установка обновлений", "Automatically install updates");
    public string LUpdatesAutoInstallDesc => L("Скачивать и применять доступные обновления без лишних подтверждений", "Download and apply available updates without extra confirmation");
    public string LOnLabel => L("Вкл.", "On");
    public string LOffLabel => L("Выкл.", "Off");

    // Settings
    public string LSettingsSubtitle => L("Персонализация, автозапуск служб, меню трея и сетевые параметры", "Personalization, service autostart, tray menu, and network options");
    public string LSettingsSearchPlaceholder => L("Найти параметр...", "Find a setting...");
    public string LSettingsPersonalizationHeader => L("Персонализация и интерфейс", "Personalization & Interface");
    public string LSettingsThemeTitle => L("Тема оформления", "App theme");
    public string LSettingsThemeDesc => L("Системная, тёмная или светлая", "System, dark, or light");
    public string LSettingsThemeSystem => L("Системная", "System");
    public string LSettingsThemeDark => L("Тёмная", "Dark");
    public string LSettingsThemeLight => L("Светлая", "Light");
    public string LSettingsLangTitle => L("Язык интерфейса", "Interface language");
    public string LSettingsLangDesc => L("Русский или английский язык", "Russian or English language");
    public string LSettingsHwAccelTitle => L("Аппаратное ускорение", "Hardware acceleration");
    public string LSettingsHwAccelOnDesc => L("Использовать GPU для плавности интерфейса", "Use GPU for smooth UI animations");
    public string LSettingsHwAccelOffDesc => L("GPU отключён — интерфейс может работать менее плавно", "GPU disabled — UI may feel less smooth");
    public string LSettingsAutostartHeader => L("Служба и автозапуск", "Service & Autostart");
    public string LSettingsAutostartWinwsTitle => L("Автозапуск службы winws", "winws service autostart");
    public string LSettingsAutostartWinwsDesc => L("Служба обхода запускается вместе с Windows", "DPI bypass service starts with Windows");
    public string LSettingsAutostartAppTitle => L("Автозапуск программы", "Launch app on startup");
    public string LSettingsAutostartAppDesc => L("Открывать Zapret FK автоматически при входе", "Open Zapret FK automatically at sign-in");
    public string LSettingsStartMinTitle => L("Запускаться свёрнутым в трей", "Start minimized to tray");
    public string LSettingsStartMinDesc => L("Скрывать окно при автозапуске системы", "Hide main window on Windows startup");
    public string LSettingsCloseToTrayTitle => L("Сворачивать в трей при закрытии", "Minimize to tray on close");
    public string LSettingsCloseToTrayDesc => L("Кнопка закрытия прячет окно в трей", "Close button hides window to system tray");
    public string LSettingsAutostartProxyTitle => L("Автозапуск прокси Telegram", "Telegram proxy autostart");
    public string LSettingsAutostartProxyDesc => L("Автостарт MTProto-прокси при открытии", "Auto-start MTProto proxy when app opens");
    public string LSettingsNetworkHeader => L("Сеть и совместимость", "Network & Compatibility");
    public string LSettingsFlushDnsTitle => L("Очищать кэш DNS при старте", "Flush DNS cache on start");
    public string LSettingsFlushDnsDesc => L("Сброс системного кэша (ipconfig /flushdns)", "Reset system cache (ipconfig /flushdns)");
    public string LSettingsDisableQuicTitle => L("Отключение QUIC (HTTP/3)", "Disable QUIC (HTTP/3)");
    public string LSettingsDisableQuicDesc => L("Переводит браузеры на TCP HTTP/2 для видео", "Switches browsers to TCP HTTP/2 for video");
    public string LSettingsNetOptTitle => L("Оптимизация сети (LSO / RSC / TCP)", "Network optimization (LSO / RSC / TCP)");
    public string LSettingsNetOptDesc => L("Отключает LSO/RSC на адаптере для WinDivert", "Disables adapter LSO/RSC for WinDivert");
    public string LSettingsLogsUpdatesHeader => L("Журнал и обновления", "Logs & Updates");
    public string LSettingsLogsTitle => L("Вести журнал работы (логи)", "Enable activity log");
    public string LSettingsLogsDesc => L("Запись событий; отключение снижает нагрузку", "Record events; disabling lowers overhead");
    public string LSettingsAutoCheckTitle => L("Автопроверка обновлений", "Auto-check updates");
    public string LSettingsAutoCheckDesc => L("Проверять свежие релизы Zapret FK при старте", "Check for new Zapret FK releases at startup");
    public string LSettingsAutoInstallTitle => L("Автоустановка обновлений", "Auto-install updates");
    public string LSettingsAutoInstallDesc => L("Скачивать и применять обновления автоматически", "Download and apply updates automatically");
    public string LSettingsTrayHeader => L("Контекстное меню в трее", "Tray Context Menu");
    public string LSettingsTrayStrategies => L("Стратегии", "Strategies");
    public string LSettingsTrayGameFilter => L("Game Filter", "Game Filter");
    public string LSettingsTrayIpset => L("IPSet фильтр", "IPSet filter");
    public string LSettingsTrayOpenSection => L("Открыть раздел", "Open section");
    public string LSettingsTrayTools => L("Инструменты", "Tools");
    public string LSettingsTrayQuick => L("Быстрые опции", "Quick options");
    public string LSettingsEmptyHint => L(
        "Попробуйте ввести другое ключевое слово (например: тема, трей, dns, quic, прокси).",
        "Try a different keyword (e.g. theme, tray, dns, quic, proxy).");
    public string LSettingsResetSearchBtn => L("Сбросить поиск", "Reset search");

    // About
    public string LAboutVersion => UpdatesService.CurrentAppVersion;
    public string LAboutSubtitle => L(
        "Графический менеджер обхода DPI для Windows на базе winws и WinDivert. Включает автоподбор стратегий, управление списками доменов, смену DNS, редактор hosts, диагностику сети и встроенный Telegram-прокси.",
        "Graphical DPI bypass manager for Windows powered by winws and WinDivert. Includes automatic strategy selection, domain list management, DNS switching, a hosts editor, network diagnostics, and a built-in Telegram proxy.");
    public string LAboutLinksHeader => L("СОЦСЕТИ", "SOCIALS");
    public string LAboutDonateTitle => L("Поддержка автора", "Support the Author");
    public string LAboutDonateDesc => L(
        "Если вам нравится программа — вы можете сказать спасибо автору и поддержать выход новых версий",
        "If you enjoy Zapret FK, you can thank the author and support future releases");
    public string LAboutDonateBtn => L("Поддержать", "Donate");
    public string LAboutCliTitle => L("Попробовать CLI версию", "Try CLI Version");
    public string LAboutCliDesc => L(
        "Облегчённая консольная версия Zapret FK CLI с тем же ядром winws и общими стратегиями для терминала.",
        "Lightweight console edition Zapret FK CLI with the same winws engine and shared terminal strategies.");
    public string LAboutCliBtn => L("Попробовать", "Try CLI");

    partial void OnLanguageIndexChanged(int value)
    {
        ApplyLanguageRefresh();
    }

    internal void ApplyLanguageRefresh()
    {
        UpdateDnsPresetLocalization();

        if (!IsAnyUpdateChecking)
        {
            if (_latestUpdates.Count == 0)
            {
                UpdatesHeroTitle = L("Проверка обновлений", "Check for updates");
                UpdatesLastCheckText = L("Нажмите кнопку справа для проверки", "Click the button on the right to check");
                FlowsealUpdateStatus = L("Проверка версии...", "Checking version...");
                CoreUpdateStatus = L(
                    $"Установлена версия ядра ({UpdatesService.ReadLocalCoreVersion(_winwsService.IsCurrentEngineV2())})",
                    $"Installed engine version ({UpdatesService.ReadLocalCoreVersion(_winwsService.IsCurrentEngineV2())})");
                TgProxyUpdateStatus = L("Проверка версии...", "Checking version...");
                AppUpdateStatus = L(
                    $"Установлена версия {UpdatesService.CurrentAppVersion}",
                    $"Installed version {UpdatesService.CurrentAppVersion}");
                string chk = L("Проверить", "Check");
                FlowsealActionButtonText = chk;
                CoreActionButtonText = chk;
                TgProxyActionButtonText = chk;
                AppActionButtonText = chk;
            }
            else
            {
                foreach (var kvp in _latestUpdates)
                {
                    ApplyUpdateOutcome(kvp.Key, kvp.Value);
                }
                RefreshUpdateHeroStatus();
            }
        }

        if (string.Equals(CurrentDnsName, "По умолчанию", StringComparison.Ordinal) ||
            string.Equals(CurrentDnsName, "Default", StringComparison.Ordinal))
        {
            CurrentDnsName = L("По умолчанию", "Default");
        }

        TgProxyConnectionsText = TgProxyConnectionsText.Contains("акт.", StringComparison.Ordinal) || TgProxyConnectionsText.Contains("active", StringComparison.Ordinal)
            ? (IsEnglish ? TgProxyConnectionsText.Replace(" акт. / ", " active / ").Replace(" всего", " total") : TgProxyConnectionsText.Replace(" active / ", " акт. / ").Replace(" total", " всего"))
            : L("0 акт. / 0 всего", "0 active / 0 total");

        TgDcPingText = IsEnglish
            ? TgDcPingText.Replace("Таймаут", "Timeout").Replace(" мс", " ms")
            : TgDcPingText.Replace("Timeout", "Таймаут").Replace(" ms", " мс");

        TgWsStatusText = IsEnglish
            ? TgWsStatusText
                .Replace("Проверка...", "Checking...")
                .Replace("Доступен · ", "Online · ")
                .Replace("Блок · CF fallback", "Blocked · CF fallback")
                .Replace("Недоступен", "Offline")
                .Replace(" мс", " ms")
            : TgWsStatusText
                .Replace("Checking...", "Проверка...")
                .Replace("Online · ", "Доступен · ")
                .Replace("Blocked · CF fallback", "Блок · CF fallback")
                .Replace("Offline", "Недоступен")
                .Replace(" ms", " мс");

        App.TrayService?.UpdateStatus(IsZapretRunning, IsVpnAlertVisible);

        DnsPurityStatus = LocalizeDnsPurityStatus(DnsPurityStatus);
        DnsPurityDescription = LocalizeDnsPurityDesc(DnsPurityDescription);
        PacketLossStatus = LocalizePacketLossStatus(PacketLossStatus);
        PacketLossDescription = LocalizePacketLossDesc(PacketLossDescription);

        foreach (DiagnosticServiceItem item in DiagnosticServices)
        {
            item.StatusText = LocalizeDiagnosticStatus(item.StatusText);
            item.LatencyText = LocalizeDiagnosticLatency(item.LatencyText);
        }

        OnPropertyChanged(string.Empty);
    }

    internal string LocalizeDiagnosticStatus(string raw)
    {
        if (string.Equals(raw, "Доступен", StringComparison.Ordinal) || string.Equals(raw, "Available", StringComparison.Ordinal))
            return L("Доступен", "Available");
        if (string.Equals(raw, "Недоступен", StringComparison.Ordinal) || string.Equals(raw, "Unavailable", StringComparison.Ordinal))
            return L("Недоступен", "Unavailable");
        if (string.Equals(raw, "Ожидание", StringComparison.Ordinal) || string.Equals(raw, "Waiting", StringComparison.Ordinal))
            return L("Ожидание", "Waiting");
        if (string.Equals(raw, "Проверка...", StringComparison.Ordinal) || string.Equals(raw, "Checking...", StringComparison.Ordinal))
            return L("Проверка...", "Checking...");
        if (string.Equals(raw, "Блок DPI", StringComparison.Ordinal) || string.Equals(raw, "DPI Blocked", StringComparison.Ordinal))
            return L("Блок DPI", "DPI Blocked");
        if (string.Equals(raw, "Таймаут", StringComparison.Ordinal) || string.Equals(raw, "Timeout", StringComparison.Ordinal))
            return L("Таймаут", "Timeout");
        return raw;
    }

    internal string LocalizeDiagnosticLatency(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return raw;
        if (IsEnglish)
        {
            return raw
                .Replace(" мс", " ms")
                .Replace("Подключение...", "Connecting...")
                .Replace("Таймаут TCP/TLS", "TCP/TLS timeout")
                .Replace("Таймаут соединения", "Connection timeout")
                .Replace("Нет ответа", "No response")
                .Replace("Ошибка DNS", "DNS error");
        }
        return raw
            .Replace(" ms", " мс")
            .Replace("Connecting...", "Подключение...");
    }

    internal string LocalizeDnsPurityStatus(string raw)
    {
        if (!IsEnglish)
        {
            return raw == "No spoofing" ? "Заглушек нет" : raw;
        }
        return raw switch
        {
            "Заглушек нет" => "No spoofing",
            "Возможна подмена" => "Possible spoofing",
            "DNS-заглушка" => "DNS spoofing",
            _ => raw
        };
    }

    internal string LocalizeDnsPurityDesc(string raw)
    {
        if (!IsEnglish)
        {
            return raw == "Checking system DNS consistency against public resolvers..."
                ? "Проверка соответствия системного DNS и публичных резолверов..."
                : raw;
        }
        if (raw.StartsWith("Проверка соответствия системного DNS", StringComparison.Ordinal))
            return "Checking system DNS consistency against public resolvers...";
        if (raw.Contains("Системный DNS", StringComparison.Ordinal))
            return "System DNS matches public resolvers; no censorship redirects detected.";
        return raw;
    }

    internal string LocalizePacketLossStatus(string raw)
    {
        if (!IsEnglish)
        {
            return raw.EndsWith("% loss", StringComparison.Ordinal) ? raw.Replace("% loss", "% потерь") : raw;
        }
        return raw.EndsWith("% потерь", StringComparison.Ordinal) ? raw.Replace("% потерь", "% loss") : raw;
    }

    internal string LocalizePacketLossDesc(string raw)
    {
        if (!IsEnglish)
        {
            return raw == "Waiting for packet delivery probe to 1.1.1.1 / 8.8.8.8 / 77.88.8.8..."
                ? "Ожидание замера доставки пакетов до 1.1.1.1 / 8.8.8.8 / 77.88.8.8..."
                : raw;
        }
        if (raw.StartsWith("Ожидание замера доставки", StringComparison.Ordinal))
            return "Waiting for packet delivery probe to 1.1.1.1 / 8.8.8.8 / 77.88.8.8...";
        if (raw.StartsWith("Средняя доставка", StringComparison.Ordinal))
            return raw.Replace("Средняя доставка", "Average delivery").Replace("мс", "ms").Replace("без потерь", "zero loss");
        return raw;
    }

    private void UpdateDnsPresetLocalization()
    {
        foreach (DnsPresetItem preset in DnsPresets)
        {
            switch (preset.Id)
            {
                case "cloudflare":
                    preset.Description = L(
                        "Максимальная скорость, защита от слежки провайдера и обход цензуры.",
                        "Maximum speed, ISP tracking protection, and censorship bypass.");
                    break;
                case "google":
                    preset.Description = L(
                        "Глобальная надежность и высочайшая доступность узлов Google.",
                        "Global reliability and top availability from Google infrastructure.");
                    break;
                case "yandex":
                    preset.Name = L("Яндекс", "Yandex");
                    preset.Description = L(
                        "Быстрый российский DNS с серверами по всей РФ и защитой от вредоносных сайтов.",
                        "Fast Russian DNS with edge nodes and protection against malicious sites.");
                    break;
                case "quad9":
                    preset.Description = L(
                        "Швейцарский фонд приватности, блокировка угроз безопасности и вирусов.",
                        "Swiss privacy foundation blocking security threats and malware.");
                    break;
                case "adguard":
                    preset.Description = L(
                        "Фильтрация рекламы, трекеров и вредоносных фишинговых сайтов.",
                        "Blocks ads, trackers, and malicious phishing domains.");
                    break;
                case "comss":
                    preset.Description = L(
                        "Оптимален для пользователей из РФ, помогает с заблокированными доменами.",
                        "Optimized for Russian users, helps access blocked domains.");
                    break;
            }
        }
    }
}
