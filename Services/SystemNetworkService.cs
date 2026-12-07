using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

public readonly record struct TcpGlobalState(
    bool TimestampsEnabled,
    bool RscEnabled,
    bool AutoTuningDisabled);

public readonly record struct SystemConflictItem(
    string Id,
    string Title,
    string Description,
    bool CanAutoFix);

public readonly record struct SystemConflictReport(
    bool HasConflict,
    string PrimaryTitle,
    string PrimaryDescription,
    bool CanAutoFixPrimary,
    IReadOnlyList<SystemConflictItem> Items);

/// <summary>
/// Headless Windows network compatibility & conflict service (portable to CLI):
/// manages TCP Timestamps, BFE, conflicting bypass services/apps, hosts/path traps,
/// and dynamic Windows 11 NIC LSO/RSC optimization for WinDivert.
/// </summary>
public static class SystemNetworkService
{
    private const string NicClassRegPath =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    private const string MultimediaProfileRegPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    private static readonly string[] ConflictingBypassServices =
        ["GoodbyeDPI", "discordfix_zapret", "winws1", "winws2"];

    private static readonly (string Pattern, string DisplayName)[] ConflictingAppSignatures =
    [
        ("adguardsvc", "AdGuard"),
        ("killer", "Killer Network"),
        ("intelconnectivity", "Intel Connectivity"),
        ("icps", "Intel Connectivity"),
        ("tracSrvWrapper", "Check Point VPN"),
        ("epwd", "Check Point Endpoint"),
        ("smartbyte", "SmartByte Network")
    ];

    public static async Task<TcpGlobalState> ReadTcpGlobalStateAsync(CancellationToken ct = default)
    {
        CommandResult res = await ProcessRunner.RunHiddenAsync(
            "cmd.exe",
            "/c chcp 437 >nul && netsh interface tcp show global",
            3000,
            Encoding.UTF8,
            ct).ConfigureAwait(false);

        string text = res.StdOut;
        if (string.IsNullOrWhiteSpace(text))
        {
            return new TcpGlobalState(TimestampsEnabled: true, RscEnabled: false, AutoTuningDisabled: false);
        }

        bool timestampsEnabled = true;
        bool rscEnabled = false;
        bool autoTuningDisabled = false;

        foreach (string rawLine in text.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Contains("1323", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Timestamps", StringComparison.OrdinalIgnoreCase))
            {
                timestampsEnabled = !IsDisabledValue(line);
            }
            else if (line.Contains("Coalescing", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("объединен", StringComparison.OrdinalIgnoreCase))
            {
                rscEnabled = IsEnabledValue(line);
            }
            else if (line.Contains("Auto-Tuning", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("автонастр", StringComparison.OrdinalIgnoreCase))
            {
                autoTuningDisabled = IsDisabledValue(line);
            }
        }

        return new TcpGlobalState(timestampsEnabled, rscEnabled, autoTuningDisabled);
    }

    public static async Task EnsureTcpTimestampsAsync(Action<string, LogLevel>? log = null, CancellationToken ct = default)
    {
        try
        {
            TcpGlobalState tcp = await ReadTcpGlobalStateAsync(ct).ConfigureAwait(false);
            if (tcp.TimestampsEnabled && !tcp.AutoTuningDisabled)
            {
                return;
            }

            if (!tcp.TimestampsEnabled)
            {
                bool ok = await RunNetshOrElevateAsync("interface tcp set global timestamps=enabled").ConfigureAwait(false);
                if (ok)
                {
                    log?.Invoke("[TCP] Включены RFC 1323 Timestamps для стабильного обхода", LogLevel.Info);
                }
            }

            if (tcp.AutoTuningDisabled)
            {
                await RunNetshOrElevateAsync("interface tcp set global autotuninglevel=normal").ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    public static async Task<bool> IsWinDivertNetworkOptimizationActiveAsync()
    {
        try
        {
            TcpGlobalState tcp = await ReadTcpGlobalStateAsync().ConfigureAwait(false);
            if (tcp.RscEnabled || !tcp.TimestampsEnabled)
            {
                return false;
            }

            using RegistryKey? mmKey = Registry.LocalMachine.OpenSubKey(MultimediaProfileRegPath);
            object? throttle = mmKey?.GetValue("NetworkThrottlingIndex");
            bool throttlingDisabled = throttle is int i && unchecked((uint)i) == uint.MaxValue;
            if (!throttlingDisabled)
            {
                return false;
            }

            return !AnyActivePhysicalNicHasLsoEnabled();
        }
        catch
        {
            return false;
        }
    }

    public static bool AnyActivePhysicalNicHasLsoEnabled()
    {
        try
        {
            var activeGuids = new HashSet<string>(
                NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .Select(n => n.Id),
                StringComparer.OrdinalIgnoreCase);

            if (activeGuids.Count == 0)
            {
                return false;
            }

            using RegistryKey? classKey = Registry.LocalMachine.OpenSubKey(NicClassRegPath);
            if (classKey == null)
            {
                return false;
            }

            foreach (string subName in classKey.GetSubKeyNames())
            {
                using RegistryKey? nicKey = classKey.OpenSubKey(subName);
                string? cfgId = nicKey?.GetValue("NetCfgInstanceId")?.ToString();
                if (string.IsNullOrEmpty(cfgId) || !activeGuids.Contains(cfgId))
                {
                    continue;
                }

                string? lsoV4 = nicKey?.GetValue("*LsoV2IPv4")?.ToString();
                string? lsoV6 = nicKey?.GetValue("*LsoV2IPv6")?.ToString();
                if (lsoV4 == "1" || lsoV6 == "1")
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    public static async Task<bool> ApplyWinDivertNetworkOptimizationAsync(bool enable, Action<string, LogLevel>? log = null)
    {
        try
        {
            string lsoState = enable ? "Disabled" : "Enabled";
            string rscGlobal = enable ? "disabled" : "enabled";
            string lsoReg = enable ? "0" : "1";
            string throttleReg = enable ? "4294967295" : "10";
            string respReg = enable ? "0" : "20";

            string psCommands =
                $"$adapters = Get-NetAdapter | Where-Object {{ -not $_.Virtual -and $_.Status -eq 'Up' }}; " +
                $"foreach ($a in $adapters) {{ " +
                $"Set-NetAdapterLso -Name $a.Name -IPv4State {lsoState} -IPv6State {lsoState} -ErrorAction SilentlyContinue; " +
                $"Set-NetAdapterRsc -Name $a.Name -IPv4State {lsoState} -IPv6State {lsoState} -ErrorAction SilentlyContinue; " +
                $"Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*LsoV2IPv4' -RegistryValue {lsoReg} -ErrorAction SilentlyContinue; " +
                $"Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*LsoV2IPv6' -RegistryValue {lsoReg} -ErrorAction SilentlyContinue " +
                $"}}";

            string encodedPs = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCommands));

            string batchCmd = enable
                ? $"netsh int tcp set global autotuninglevel=normal >nul && " +
                  $"netsh int tcp set global timestamps=enabled >nul && " +
                  $"netsh int tcp set global rsc=disabled >nul && " +
                  $"netsh int tcp set global hystart=enabled >nul && " +
                  $"netsh int tcp set global prr=enabled >nul && " +
                  $"netsh int tcp set global fastopen=enabled >nul && " +
                  $"netsh int tcp set global fastopenfallback=enabled >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v NetworkThrottlingIndex /t REG_DWORD /d {throttleReg} /f >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v SystemResponsiveness /t REG_DWORD /d {respReg} /f >nul && " +
                  $"powershell -NoProfile -ExecutionPolicy Bypass -EncodedCommand {encodedPs} && " +
                  $"ipconfig /flushdns >nul"
                : $"netsh int tcp set global rsc={rscGlobal} >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v NetworkThrottlingIndex /t REG_DWORD /d {throttleReg} /f >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v SystemResponsiveness /t REG_DWORD /d {respReg} /f >nul && " +
                  $"powershell -NoProfile -ExecutionPolicy Bypass -EncodedCommand {encodedPs} && " +
                  $"ipconfig /flushdns >nul";

            bool ok;
            if (ProcessRunner.IsAdministrator())
            {
                CommandResult res = await ProcessRunner.RunHiddenAsync("cmd.exe", $"/c {batchCmd}", 15000).ConfigureAwait(false);
                ok = res.Ok;
            }
            else
            {
                ok = await ProcessRunner.RunElevatedAsync("cmd.exe", $"/c {batchCmd}", 18000).ConfigureAwait(false);
            }

            if (ok)
            {
                log?.Invoke(
                    enable
                        ? "Применена совместимость Windows 11 для WinDivert (LSO/RSC отключены, TCP Timestamps включены)"
                        : "Сетевые параметры Windows (LSO/RSC) возвращены к стандартным",
                    enable ? LogLevel.Success : LogLevel.Info);
            }
            else
            {
                log?.Invoke("Не удалось изменить параметры LSO/RSC (требуются права администратора)", LogLevel.Warning);
            }

            return ok;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка настройки сети WinDivert: {ex.Message}", LogLevel.Warning);
            return false;
        }
    }

    public static async Task<SystemConflictReport> CheckSystemConflictsAsync(CancellationToken ct = default)
    {
        var items = new List<SystemConflictItem>();

        Task<CommandResult> bfeTask = ProcessRunner.RunHiddenAsync("sc.exe", "query BFE", 2000, Encoding.UTF8, ct);
        Task<TcpGlobalState> tcpTask = ReadTcpGlobalStateAsync(ct);
        Task<string?> conflictServicesTask = FindConflictingBypassServicesAsync(ct);
        await Task.WhenAll(bfeTask, tcpTask, conflictServicesTask).ConfigureAwait(false);

        // 1. Base Filtering Engine (required by WinDivert)
        if (!bfeTask.Result.StdOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
        {
            items.Add(new SystemConflictItem(
                "bfe",
                "Отключена служба BFE",
                "Базовая служба фильтрации Windows не запущена — WinDivert не сможет перехватывать трафик.",
                CanAutoFix: true));
        }

        // 2. Conflicting third-party bypass services
        string? foundServices = conflictServicesTask.Result;
        if (!string.IsNullOrEmpty(foundServices))
        {
            items.Add(new SystemConflictItem(
                "conflict_service",
                "Конфликт служб обхода",
                $"Найдены мешающие службы ({foundServices}). Они перехватывают пакеты раньше Zapret.",
                CanAutoFix: true));
        }

        // 3. RFC 1323 TCP Timestamps disabled (breaks fooling=ts strategies)
        if (!tcpTask.Result.TimestampsEnabled)
        {
            items.Add(new SystemConflictItem(
                "timestamps",
                "Отключены TCP Timestamps",
                "В Windows выключены метки времени TCP (RFC 1323) — стратегии ALT/YouTube не будут работать.",
                CanAutoFix: true));
        }

        // 4. Known DPI-breaking software processes/services
        string? conflictApp = DetectConflictingSoftware();
        if (!string.IsNullOrEmpty(conflictApp))
        {
            items.Add(new SystemConflictItem(
                "conflict_app",
                $"Мешает ПО: {conflictApp}",
                $"{conflictApp} фильтрует или изменяет трафик на уровне драйвера и может ломать обход DPI.",
                CanAutoFix: false));
        }

        // 5. Hosts entries overriding YouTube domains
        if (HasActiveYouTubeHostsEntries())
        {
            items.Add(new SystemConflictItem(
                "hosts_youtube",
                "Записи YouTube в hosts",
                "В файле hosts есть правила для youtube.com или youtu.be — они могут блокировать доступ.",
                CanAutoFix: true));
        }

        // 6. Install path inside OneDrive or Cyrillic path
        string? pathIssue = DetectPathIssue();
        if (!string.IsNullOrEmpty(pathIssue))
        {
            items.Add(new SystemConflictItem(
                "bad_path",
                "Проблемная папка установки",
                pathIssue,
                CanAutoFix: false));
        }

        if (items.Count == 0)
        {
            return new SystemConflictReport(false, string.Empty, string.Empty, false, items);
        }

        SystemConflictItem primary = items[0];
        return new SystemConflictReport(
            HasConflict: true,
            PrimaryTitle: primary.Title,
            PrimaryDescription: primary.Description,
            CanAutoFixPrimary: primary.CanAutoFix,
            Items: items);
    }

    public static async Task<bool> FixSystemConflictsAsync(
        SystemConflictReport report,
        Action<string, LogLevel>? log = null)
    {
        bool anyChanged = false;

        foreach (SystemConflictItem item in report.Items)
        {
            if (!item.CanAutoFix)
            {
                continue;
            }

            switch (item.Id)
            {
                case "bfe":
                {
                    bool ok = await RunElevatedOrDirectCmdAsync("sc config BFE start= auto >nul & sc start BFE >nul").ConfigureAwait(false);
                    if (ok)
                    {
                        log?.Invoke("Служба BFE (Base Filtering Engine) запущена", LogLevel.Success);
                        anyChanged = true;
                    }
                    break;
                }
                case "conflict_service":
                {
                    var cmds = new List<string>();
                    foreach (string svc in ConflictingBypassServices)
                    {
                        cmds.Add($"net stop \"{svc}\" >nul 2>&1 & sc delete \"{svc}\" >nul 2>&1");
                    }
                    cmds.Add("net stop WinDivert >nul 2>&1 & sc delete WinDivert >nul 2>&1");
                    cmds.Add("net stop WinDivert14 >nul 2>&1 & sc delete WinDivert14 >nul 2>&1");

                    bool ok = await RunElevatedOrDirectCmdAsync(string.Join(" & ", cmds)).ConfigureAwait(false);
                    log?.Invoke(
                        ok ? "Конфликтующие службы обхода остановлены и удалены" : "Не удалось удалить некоторые службы (проверьте права администратора)",
                        ok ? LogLevel.Success : LogLevel.Warning);
                    if (ok) anyChanged = true;
                    break;
                }
                case "timestamps":
                {
                    bool ok = await RunNetshOrElevateAsync("interface tcp set global timestamps=enabled").ConfigureAwait(false);
                    if (ok)
                    {
                        log?.Invoke("Включены TCP Timestamps (RFC 1323)", LogLevel.Success);
                        anyChanged = true;
                    }
                    break;
                }
                case "hosts_youtube":
                {
                    HostsService.HostsReadResult read = HostsService.ReadHosts();
                    if (read.Success)
                    {
                        string filtered = string.Join(
                            Environment.NewLine,
                            read.Content
                                .Split(["\r\n", "\r", "\n"], StringSplitOptions.None)
                                .Where(line =>
                                {
                                    string t = line.Trim();
                                    return t.StartsWith('#') ||
                                           (!t.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) &&
                                            !t.Contains("youtu.be", StringComparison.OrdinalIgnoreCase));
                                }));
                        HostsService.HostsWriteResult write = await HostsService.SaveHostsAsync(filtered + Environment.NewLine).ConfigureAwait(false);
                        if (write.Success)
                        {
                            log?.Invoke("Удалены мешающие записи YouTube из системного hosts", LogLevel.Success);
                            anyChanged = true;
                        }
                    }
                    break;
                }
            }
        }

        return anyChanged;
    }

    private static async Task<string?> FindConflictingBypassServicesAsync(CancellationToken ct)
    {
        Task<CommandResult>[] queries = ConflictingBypassServices
            .Select(s => ProcessRunner.RunHiddenAsync("sc.exe", $"query \"{s}\"", 1600, Encoding.UTF8, ct))
            .ToArray();

        CommandResult[] results = await Task.WhenAll(queries).ConfigureAwait(false);
        var found = new List<string>();
        for (int i = 0; i < ConflictingBypassServices.Length; i++)
        {
            if (results[i].Ok)
            {
                found.Add(ConflictingBypassServices[i]);
            }
        }

        return found.Count > 0 ? string.Join(", ", found) : null;
    }

    private static string? DetectConflictingSoftware()
    {
        try
        {
            Process[] procs = Process.GetProcesses();
            try
            {
                foreach (Process p in procs)
                {
                    string name = p.ProcessName;
                    foreach ((string pattern, string displayName) in ConflictingAppSignatures)
                    {
                        if (name.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                        {
                            return displayName;
                        }
                    }
                }
            }
            finally
            {
                foreach (Process p in procs) p.Dispose();
            }
        }
        catch
        {
        }

        return null;
    }

    private static bool HasActiveYouTubeHostsEntries()
    {
        try
        {
            string hostsPath = HostsService.HostsFilePath;
            if (!File.Exists(hostsPath))
            {
                return false;
            }

            foreach (string raw in File.ReadLines(hostsPath))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                if (line.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static string? DetectPathIssue()
    {
        string path = AppPaths.BasePath;
        if (Regex.IsMatch(path, @"[\u0400-\u04FF]"))
        {
            return "Путь к папке Zapret содержит кириллицу — рекомендуется переместить программу например в C:\\zapret.";
        }

        string? oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrWhiteSpace(oneDrive) &&
            path.StartsWith(oneDrive.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return "Zapret установлен внутри папки OneDrive — это может мешать работе драйвера и списков.";
        }

        return null;
    }

    public static async Task<(bool Success, string AdapterName, string? Error)> RestartActiveNetworkAdapterAsync(
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        string adapter = DnsService.SanitizeAdapterName(DnsService.DetectPrimaryAdapterName());
        if (string.IsNullOrWhiteSpace(adapter))
        {
            return (false, string.Empty, "Активный сетевой адаптер не найден.");
        }

        log?.Invoke($"Перезапуск сетевого адаптера «{adapter}»...", LogLevel.Info);

        try
        {
            string escapedPs = adapter.Replace("'", "''");
            string disableNetsh = $"interface set interface name=\"{adapter}\" admin=disabled";
            string enableNetsh = $"interface set interface name=\"{adapter}\" admin=enabled";

            if (ProcessRunner.IsAdministrator())
            {
                CommandResult dis = await ProcessRunner.RunHiddenAsync("netsh.exe", disableNetsh, 5000, ct: ct).ConfigureAwait(false);
                if (!dis.Ok)
                {
                    await ProcessRunner.RunHiddenAsync(
                        "powershell.exe",
                        $"-NoProfile -Command \"Disable-NetAdapter -Name '{escapedPs}' -Confirm:$false\"",
                        6000,
                        ct: ct).ConfigureAwait(false);
                }

                await Task.Delay(1200, ct).ConfigureAwait(false);

                CommandResult en = await ProcessRunner.RunHiddenAsync("netsh.exe", enableNetsh, 5000, ct: ct).ConfigureAwait(false);
                if (!en.Ok)
                {
                    await ProcessRunner.RunHiddenAsync(
                        "powershell.exe",
                        $"-NoProfile -Command \"Enable-NetAdapter -Name '{escapedPs}' -Confirm:$false\"",
                        6000,
                        ct: ct).ConfigureAwait(false);
                }

                await DnsService.FlushDnsAsync().ConfigureAwait(false);
            }
            else
            {
                string fullCmd = $"/c netsh {disableNetsh} & timeout /t 2 /nobreak >nul & netsh {enableNetsh} & ipconfig /flushdns";
                bool ok = await ProcessRunner.RunElevatedAsync("cmd.exe", fullCmd, 16000).ConfigureAwait(false);
                if (!ok)
                {
                    return (false, adapter, "Требуются права администратора для перезапуска адаптера.");
                }
            }

            // Wait briefly for Windows link & DHCP/IPv4 to come back UP
            for (int i = 0; i < 10; i++)
            {
                bool up = NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                    string.Equals(n.Name, adapter, StringComparison.OrdinalIgnoreCase) &&
                    n.OperationalStatus == OperationalStatus.Up);
                if (up)
                {
                    break;
                }
                await Task.Delay(400, ct).ConfigureAwait(false);
            }

            log?.Invoke($"Интернет на адаптере «{adapter}» перезапущен", LogLevel.Success);
            return (true, adapter, null);
        }
        catch (OperationCanceledException)
        {
            return (false, adapter, "Операция прервана.");
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка перезапуска адаптера «{adapter}»: {ex.Message}", LogLevel.Error);
            return (false, adapter, ex.Message);
        }
    }

    private static async Task<bool> RunNetshOrElevateAsync(string netshArgs)
    {
        if (ProcessRunner.IsAdministrator())
        {
            CommandResult r = await ProcessRunner.RunHiddenAsync("netsh.exe", netshArgs, 3500).ConfigureAwait(false);
            return r.Ok;
        }

        return await ProcessRunner.RunElevatedAsync("netsh.exe", netshArgs, 10000).ConfigureAwait(false);
    }

    private static async Task<bool> RunElevatedOrDirectCmdAsync(string cmdLine)
    {
        if (ProcessRunner.IsAdministrator())
        {
            CommandResult r = await ProcessRunner.RunHiddenAsync("cmd.exe", $"/c {cmdLine}", 8000).ConfigureAwait(false);
            return r.Ok;
        }

        return await ProcessRunner.RunElevatedAsync("cmd.exe", $"/c {cmdLine}", 12000).ConfigureAwait(false);
    }

    private static bool IsDisabledValue(string line) =>
        line.Contains("disabled", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("отключ", StringComparison.OrdinalIgnoreCase);

    private static bool IsEnabledValue(string line) =>
        line.Contains("enabled", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("включ", StringComparison.OrdinalIgnoreCase);
}
