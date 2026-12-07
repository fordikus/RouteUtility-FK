using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

public readonly record struct ZapretStatusSnapshot(
    bool ZapretServiceRunning,
    bool WinDivertLoaded,
    bool WinwsProcessRunning,
    bool IsAdmin,
    bool VpnActive,
    string VpnReason,
    string InstalledStrategy,
    bool WinwsExists);

public readonly record struct ForeignZapretInfo(
    bool HasForeign,
    string ForeignPath,
    bool IsService);

public readonly record struct StrategyBenchmarkOutcome(
    bool Completed,
    string BestPreset,
    int BestPingMs,
    int DiscordOk,
    int DiscordTotal,
    int YouTubeOk,
    int YouTubeTotal,
    bool Dpi16To20KbOk,
    bool HasAnyReachable,
    string FailureReason);

/// <summary>
/// Real Zapret core manager ported from zapret 1.4.2: handles flowseal-strategies.json,
/// %BIN%/%LISTS%/%GameFilterTCP%/%GameFilterUDP% substitution, IPSet filter modes,
/// SCM service `zapret` / direct winws.exe lifecycle, WinDivert cleanup, QUIC UDP:443 firewall block,
/// conflicting VPN detection/disable, Silent Doctor auto-heal, and live strategy benchmarking.
/// </summary>
public sealed class WinwsService
{
    public const string ServiceName = "zapret";
    public const string ServiceRegistrySubKey = @"SYSTEM\CurrentControlSet\Services\zapret";
    public const string QuicFirewallRuleName = "Zapret_Block_QUIC_UDP443";

    private static readonly string[] VpnProcessNames =
    [
        "happ", "happd", "happservice", "amneziavpn", "amnezia-vpn", "amneziavpn-service", "amneziawg", "amnezia",
        "wireguard", "wireguard-ui", "wg-tray", "openvpn", "openvpn-gui",
        "warp-svc", "cloudflare-warp", "outline", "xray", "sing-box",
        "v2rayn", "v2ray", "clash-verge", "clash", "nekobox", "nekoray",
        "hiddify", "hiddify-cli", "tun2socks", "goodbyedpi", "bye_dpi", "spoofdpi"
    ];

    private static readonly Regex TunnelAdapterRegex = new(
        @"tun|tap|wintun|wireguard|tailscale|amnezia|outline|sockstunnel|happ|warp|vpn|nord|proton|mullvad|xray|sing-box|clash|v2ray|planet|adguard|nekobox|hiddify",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonVpnVirtualAdapterRegex = new(
        @"vmware|virtualbox|vbox|hyper-v|vethernet|loopback|teredo|isatap|wan miniport|bluetooth|npcap|radmin|zerotier",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WinwsNoiseLineRegex = new(
        @"^(loading hostlist|loaded \d+ hosts|we have \d+ user defined desync|github version|windivert|adding |opening |initializing|[-=]{4,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WinwsErrorHintRegex = new(
        @"error|fail|denied|cannot|could not|fatal|unable|invalid|exception",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object _procLock = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private Process? _winwsChild;
    private volatile bool _intentionalStop;
    private Dictionary<string, string>? _cachedStrategies;
    private DateTime _strategiesLoadedUtc;
    private bool _isSilentDoctorRunning;
    private bool _tcpTimestampsChecked;
    private bool? _quicRuleApplied;

    public bool IsManagedChildRunning
    {
        get
        {
            lock (_procLock)
            {
                return _winwsChild != null && !_winwsChild.HasExited;
            }
        }
    }

    public void InvalidateStrategiesCache()
    {
        _cachedStrategies = null;
        _strategiesLoadedUtc = DateTime.MinValue;
    }

    public static string NormalizeStrategyName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "general ALT11";
        }

        string cleaned = name
            .Replace("(", string.Empty, StringComparison.Ordinal)
            .Replace(")", string.Empty, StringComparison.Ordinal);

        while (cleaned.Contains("  ", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        }

        return cleaned.Trim();
    }

    public IReadOnlyList<string> GetAllStrategyNames() => LoadStrategies().Keys.ToList();

    public Dictionary<string, string> LoadStrategies()
    {
        if (_cachedStrategies != null && (DateTime.UtcNow - _strategiesLoadedUtc).TotalSeconds < 10)
        {
            return _cachedStrategies;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            string jsonPath = AppPaths.StrategiesJsonPath;
            if (File.Exists(jsonPath))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            string key = NormalizeStrategyName(prop.Name);
                            result[key] = prop.Value.GetString() ?? string.Empty;
                        }
                    }
                }
            }
        }
        catch
        {
        }

        _cachedStrategies = result;
        _strategiesLoadedUtc = DateTime.UtcNow;
        return result;
    }

    public static string GetListFileNameForTab(int tabIndex) => tabIndex switch
    {
        1 => "list-exclude.txt",
        2 => "ipset-exclude.txt",
        _ => "list-general.txt"
    };

    public static string ReadListFile(string fileName)
    {
        AppPaths.EnsureRuntimeEnvironment();
        string safe = Path.GetFileName(fileName);
        string target = Path.Combine(AppPaths.ListsDir, safe);
        if (File.Exists(target))
        {
            return File.ReadAllText(target, Encoding.UTF8);
        }

        string bundled = Path.Combine(AppPaths.BundledDataDir, "lists", safe);
        if (File.Exists(bundled))
        {
            string text = File.ReadAllText(bundled, Encoding.UTF8);
            File.WriteAllText(target, text, new UTF8Encoding(false));
            return text;
        }

        return string.Empty;
    }

    public static bool SaveListFile(string fileName, string content, Action<string, LogLevel>? log = null)
    {
        AppPaths.EnsureRuntimeEnvironment();
        string safe = Path.GetFileName(fileName);
        string target = Path.Combine(AppPaths.ListsDir, safe);
        string text = content ?? string.Empty;

        try
        {
            string existing = File.Exists(target) ? File.ReadAllText(target, Encoding.UTF8) : string.Empty;
            if (string.Equals(existing, text, StringComparison.Ordinal))
            {
                return true;
            }

            File.WriteAllText(target, text, new UTF8Encoding(false));
            log?.Invoke($"Список {safe} сохранён", LogLevel.Success);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка сохранения списка {safe}: {ex.Message}", LogLevel.Warning);
            return false;
        }
    }

    public static string ResetListFile(string fileName, Action<string, LogLevel>? log = null)
    {
        AppPaths.EnsureRuntimeEnvironment();
        string safe = Path.GetFileName(fileName);
        string target = Path.Combine(AppPaths.ListsDir, safe);
        string bundled = Path.Combine(AppPaths.BundledDataDir, "lists", safe);

        string content = File.Exists(bundled)
            ? File.ReadAllText(bundled, Encoding.UTF8)
            : string.Empty;

        try
        {
            File.WriteAllText(target, content, new UTF8Encoding(false));
            log?.Invoke($"Список {safe} сброшен к исходным значениям по умолчанию", LogLevel.Info);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка сброса списка {safe}: {ex.Message}", LogLevel.Warning);
        }

        return content;
    }

    public static void ApplyIpsetFilterMode(int ipSetFilterIndex, Action<string, LogLevel>? log = null)
    {
        AppPaths.EnsureRuntimeEnvironment();
        string ipsetAll = Path.Combine(AppPaths.ListsDir, "ipset-all.txt");
        string ipsetBackup = Path.Combine(AppPaths.ListsDir, "ipset-all.backup.txt");
        string ipsetTxtBackup = Path.Combine(AppPaths.ListsDir, "ipset-all.txt.backup");
        const string DummyEntry = "203.0.113.113/32\n";

        try
        {
            string? resolvedBackup = File.Exists(ipsetBackup)
                ? ipsetBackup
                : (File.Exists(ipsetTxtBackup) ? ipsetTxtBackup : null);

            // 0 = none (disabled), 1 = loaded, 2 = any (all IP)
            if (ipSetFilterIndex == 0 || ipSetFilterIndex == 2)
            {
                if (File.Exists(ipsetAll))
                {
                    string content = File.ReadAllText(ipsetAll, Encoding.UTF8).Trim();
                    if (!string.IsNullOrEmpty(content) && !string.Equals(content, "203.0.113.113/32", StringComparison.Ordinal))
                    {
                        File.WriteAllText(ipsetBackup, content + "\n", new UTF8Encoding(false));
                    }
                }

                File.WriteAllText(ipsetAll, ipSetFilterIndex == 0 ? DummyEntry : string.Empty, new UTF8Encoding(false));
            }
            else
            {
                if (resolvedBackup != null)
                {
                    File.Copy(resolvedBackup, ipsetAll, overwrite: true);
                }
                else if (!File.Exists(ipsetAll) || new FileInfo(ipsetAll).Length == 0)
                {
                    File.WriteAllText(ipsetAll, DummyEntry, new UTF8Encoding(false));
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка переключения IPSet: {ex.Message}", LogLevel.Warning);
        }
    }

    public static bool IsV2Strategy(string? rawCmd) =>
        !string.IsNullOrWhiteSpace(rawCmd) &&
        (rawCmd.Contains("--lua-init", StringComparison.OrdinalIgnoreCase) ||
         rawCmd.Contains("--lua-desync", StringComparison.OrdinalIgnoreCase) ||
         rawCmd.Contains("%LUA%", StringComparison.OrdinalIgnoreCase));

    public bool IsCurrentEngineV2()
    {
        Dictionary<string, string> strategies = LoadStrategies();
        return strategies.Values.Any(IsV2Strategy) && File.Exists(AppPaths.Winws2ExePath);
    }

    public static (string Options, string Profile) ResolveYoutubeWsVars(string? mode = null)
    {
        string normalized = (mode ?? "ws-disorder").Trim().ToLowerInvariant();
        if (normalized == "disabled")
        {
            return (string.Empty, string.Empty);
        }

        const string baseOpts = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"%LUA%wssize-compensate.lua\" --lua-init=@\"%LUA%wssize-retry.lua\"";
        (string opts, string actions) = normalized switch
        {
            "ws-fake" => (
                baseOpts + " --blob=gz:0x00000000",
                "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero"),
            "ws-disorder2" => (
                baseOpts,
                "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero"),
            _ => (
                baseOpts,
                "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero")
        };

        string profile = $"--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";
        return (opts, profile);
    }

    public List<string> BuildWinwsArguments(string strategyName, int gameFilterIndex, int ipSetFilterIndex)
        => BuildWinwsLaunch(strategyName, gameFilterIndex, ipSetFilterIndex).Args;

    public (string ExePath, List<string> Args, bool IsV2) BuildWinwsLaunch(string strategyName, int gameFilterIndex, int ipSetFilterIndex)
    {
        ApplyIpsetFilterMode(ipSetFilterIndex);

        // Excluded game ports protect Fortnite (7000-9200), Rocket League (7000-9000), Steam (27000-27055)
        string gfTcp = (gameFilterIndex == 1 || gameFilterIndex == 2) ? "1024-65535" : "12";
        string gfUdp = (gameFilterIndex == 1 || gameFilterIndex == 3) ? "1024-6999,9201-26999,27060-49999" : "12";
        string gfAny = gameFilterIndex switch
        {
            1 or 2 => gfTcp,
            3 => gfUdp,
            _ => "12"
        };

        Dictionary<string, string> strategies = LoadStrategies();
        string normalizedStrategy = NormalizeStrategyName(strategyName);
        if (!strategies.TryGetValue(normalizedStrategy, out string? rawCmd) || string.IsNullOrWhiteSpace(rawCmd))
        {
            if (!strategies.TryGetValue("general ALT11", out rawCmd) &&
                !strategies.TryGetValue("general", out rawCmd))
            {
                rawCmd = string.Empty;
            }
        }

        bool isV2 = IsV2Strategy(rawCmd) && File.Exists(AppPaths.Winws2ExePath);
        string exePath = isV2 ? AppPaths.Winws2ExePath : AppPaths.WinwsExePath;
        (string ytOpts, string ytProf) = ResolveYoutubeWsVars();

        string formatted = (rawCmd ?? string.Empty)
            .Replace("%YoutubeWSOptions%", ytOpts, StringComparison.Ordinal)
            .Replace("%YoutubeWSProfile%", ytProf, StringComparison.Ordinal)
            .Replace("%BIN%", AppPaths.BinDir + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            .Replace("%LISTS%", AppPaths.ListsDir + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            .Replace("%LUA%", AppPaths.LuaDir + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            .Replace("%GameFilterTCP%", gfTcp, StringComparison.Ordinal)
            .Replace("%GameFilterUDP%", gfUdp, StringComparison.Ordinal)
            .Replace("%GameFilter%", gfAny, StringComparison.Ordinal)
            .Replace("\\\"", "\"", StringComparison.Ordinal);

        List<string> args = ParseCommandLine(formatted);
        if (isV2 && args.Count > 0 && !string.Equals(args[0], "--chdir", StringComparison.OrdinalIgnoreCase))
        {
            args.Insert(0, "--chdir");
        }

        return (exePath, args, isV2);
    }

    private static bool HasRunningWinwsProcess()
        => Process.GetProcessesByName("winws").Length > 0 ||
           Process.GetProcessesByName("winws2").Length > 0;

    private static Process[] GetRunningWinwsProcesses()
    {
        Process[] p1 = Process.GetProcessesByName("winws");
        Process[] p2 = Process.GetProcessesByName("winws2");
        if (p1.Length == 0) return p2;
        if (p2.Length == 0) return p1;
        var all = new Process[p1.Length + p2.Length];
        Array.Copy(p1, 0, all, 0, p1.Length);
        Array.Copy(p2, 0, all, p1.Length, p2.Length);
        return all;
    }

    public async Task<ZapretStatusSnapshot> GetStatusesAsync(Action<string, LogLevel>? log = null)
    {
        return await Task.Run(() => GetStatusesCore()).ConfigureAwait(false);
    }

    private (bool Active, string Reason) _cachedVpnStatus;
    private long _lastVpnCheckTick;

    private ZapretStatusSnapshot GetStatusesCore()
    {
        AppPaths.EnsureRuntimeEnvironment();

        bool svcRunning = IsAnyServiceRunningNative(
            ServiceName, "zapret2", "zapret-discord-youtube", "winws", "winws2", "zapret-discord");
        bool driverRunning = IsAnyServiceRunningNative("WinDivert", "WinDivert14", "WinDivert64");

        bool procRunning = IsManagedChildRunning || svcRunning || HasRunningWinwsProcess();
        bool zapretActive = svcRunning || procRunning;
        string installedStrategy = ReadInstalledServiceStrategy() ?? string.Empty;

        long now = Environment.TickCount64;
        if (_lastVpnCheckTick == 0 || now - _lastVpnCheckTick >= 10_000)
        {
            _lastVpnCheckTick = now;
            _cachedVpnStatus = DetectVpnConflictAsync().GetAwaiter().GetResult();
        }
        (bool vpnActive, string vpnReason) = _cachedVpnStatus;

        bool isAdmin = ProcessRunner.IsAdministrator();
        bool winwsExists = AppPaths.HasAnyWinwsEngine;

        return new ZapretStatusSnapshot(
            zapretActive,
            driverRunning,
            procRunning,
            isAdmin,
            vpnActive,
            vpnReason,
            installedStrategy,
            winwsExists);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? machineName, string? databaseName, uint dwAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hScManager, string serviceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hScObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    private static bool IsAnyServiceRunningNative(params string[] serviceNames)
    {
        const uint SC_MANAGER_CONNECT = 0x0001;
        const uint SERVICE_QUERY_STATUS = 0x0004;
        const uint SERVICE_START_PENDING = 0x00000002;
        const uint SERVICE_RUNNING = 0x00000004;

        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            foreach (string name in serviceNames)
            {
                IntPtr svc = OpenServiceW(scm, name, SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    if (QueryServiceStatus(svc, out SERVICE_STATUS status) &&
                        (status.dwCurrentState == SERVICE_RUNNING || status.dwCurrentState == SERVICE_START_PENDING))
                    {
                        return true;
                    }
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
            return false;
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static (bool HadRunningService, bool AllStopped) StopServicesNative(params string[] serviceNames)
    {
        const uint SC_MANAGER_CONNECT = 0x0001;
        const uint SERVICE_QUERY_STATUS = 0x0004;
        const uint SERVICE_STOP = 0x0020;
        const uint SERVICE_CONTROL_STOP = 0x00000001;
        const uint SERVICE_STOPPED = 0x00000001;

        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return (false, false);
        }

        bool hadRunning = false;
        bool allStopped = true;
        try
        {
            foreach (string name in serviceNames)
            {
                IntPtr svc = OpenServiceW(scm, name, SERVICE_QUERY_STATUS | SERVICE_STOP);
                if (svc == IntPtr.Zero)
                {
                    if (Marshal.GetLastWin32Error() == 5)
                    {
                        allStopped = false;
                    }
                    continue;
                }

                try
                {
                    if (!QueryServiceStatus(svc, out SERVICE_STATUS st))
                    {
                        allStopped = false;
                        continue;
                    }

                    if (st.dwCurrentState == SERVICE_STOPPED)
                    {
                        continue;
                    }

                    hadRunning = true;
                    if (!ControlService(svc, SERVICE_CONTROL_STOP, out _))
                    {
                        allStopped = false;
                    }
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }

        return (hadRunning, allStopped);
    }

    private static bool DeleteServicesNative(params string[] serviceNames)
    {
        const uint SC_MANAGER_CONNECT = 0x0001;
        const uint DELETE = 0x00010000;
        const uint SERVICE_QUERY_STATUS = 0x0004;
        const uint SERVICE_STOP = 0x0020;
        const uint SERVICE_CONTROL_STOP = 0x00000001;
        const uint SERVICE_STOPPED = 0x00000001;

        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
        {
            return false;
        }

        bool allHandled = true;
        try
        {
            foreach (string name in serviceNames)
            {
                IntPtr svc = OpenServiceW(scm, name, DELETE | SERVICE_QUERY_STATUS | SERVICE_STOP);
                if (svc == IntPtr.Zero)
                {
                    if (Marshal.GetLastWin32Error() == 5)
                    {
                        allHandled = false;
                    }
                    continue;
                }

                try
                {
                    if (QueryServiceStatus(svc, out SERVICE_STATUS st) && st.dwCurrentState != SERVICE_STOPPED)
                    {
                        ControlService(svc, SERVICE_CONTROL_STOP, out _);
                    }
                    if (!DeleteService(svc))
                    {
                        int err = Marshal.GetLastWin32Error();
                        // ERROR_SERVICE_MARKED_FOR_DELETE (1072) means delete is already queued cleanly
                        if (err != 1072)
                        {
                            allHandled = false;
                        }
                    }
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }

        return allHandled;
    }

    public async Task<ZapretStatusSnapshot> StartServiceAsync(
        string strategyName,
        int gameFilterIndex,
        int ipSetFilterIndex,
        bool autostartWinws,
        bool flushDnsOnStart,
        bool disableQuic,
        Action<string, LogLevel> log,
        Action<ZapretStatusSnapshot>? onStatusUpdate = null)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            AppPaths.EnsureRuntimeEnvironment(log);

            (string winwsExe, List<string> argsList, bool isV2) = BuildWinwsLaunch(strategyName, gameFilterIndex, ipSetFilterIndex);
            string engineName = Path.GetFileName(winwsExe);
            if (!File.Exists(winwsExe))
            {
                log($"Ошибка: {engineName} не найден в {AppPaths.BinDir}", LogLevel.Error);
                return await GetStatusesAsync(log).ConfigureAwait(false);
            }

            if (argsList.Count == 0)
            {
                log($"Ошибка: не найдены параметры запуска для стратегии {strategyName}", LogLevel.Error);
                return await GetStatusesAsync(log).ConfigureAwait(false);
            }

            await StopServiceCoreAsync(silent: true, log).ConfigureAwait(false);
            if (HasRunningWinwsProcess())
            {
                await Task.Delay(50).ConfigureAwait(false);
            }

            if (flushDnsOnStart)
            {
                await DnsService.FlushDnsAsync().ConfigureAwait(false);
            }

            if (!_tcpTimestampsChecked)
            {
                _tcpTimestampsChecked = true;
                await SystemNetworkService.EnsureTcpTimestampsAsync(log).ConfigureAwait(false);
            }

            if (disableQuic && _quicRuleApplied != true)
            {
                await ApplyQuicFirewallRuleAsync(true, log).ConfigureAwait(false);
            }

            string serviceArgs = FormatArgsForService(argsList);
            bool isPortableTemp = AppPaths.BasePath.Contains("\\Temp\\", StringComparison.OrdinalIgnoreCase);
            bool useDirect = isPortableTemp || serviceArgs.Length > 2000 || !ProcessRunner.IsAdministrator();

            if (!useDirect)
            {
                string startMode = autostartWinws ? "auto" : "demand";
                string binPathArg = $"\\\"{winwsExe}\\\" {serviceArgs}";
                CommandResult cfgRes = await ProcessRunner.RunHiddenAsync(
                    "sc.exe",
                    $"config {ServiceName} binPath= \"{binPathArg}\" DisplayName= \"zapret\" start= {startMode}",
                    4000).ConfigureAwait(false);

                if (!cfgRes.Ok || cfgRes.StdOut.Contains("1060", StringComparison.Ordinal) || cfgRes.StdErr.Contains("1060", StringComparison.Ordinal))
                {
                    await ProcessRunner.RunHiddenAsync(
                        "sc.exe",
                        $"create {ServiceName} binPath= \"{binPathArg}\" DisplayName= \"zapret\" start= {startMode}",
                        4000).ConfigureAwait(false);
                }

                await ProcessRunner.RunHiddenAsync(
                    "sc.exe",
                    $"description {ServiceName} \"Zapret DPI bypass service ({strategyName})\"",
                    2500).ConfigureAwait(false);

                try
                {
                    using RegistryKey? key = Registry.LocalMachine.CreateSubKey(ServiceRegistrySubKey, writable: true);
                    key?.SetValue("zapret-discord-youtube", strategyName, RegistryValueKind.String);
                }
                catch
                {
                }

                CommandResult startRes = await ProcessRunner.RunHiddenAsync("sc.exe", $"start {ServiceName}", 5000).ConfigureAwait(false);
                bool scmRunning = startRes.StdOut.Contains("1056", StringComparison.Ordinal) || startRes.StdErr.Contains("1056", StringComparison.Ordinal);

                if (!scmRunning)
                {
                    for (int attempt = 0; attempt < 10; attempt++)
                    {
                        CommandResult q = await ProcessRunner.RunHiddenAsync("sc.exe", $"query {ServiceName}", 2000).ConfigureAwait(false);
                        if (q.StdOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ||
                            q.StdOut.Contains("START_PENDING", StringComparison.OrdinalIgnoreCase))
                        {
                            scmRunning = true;
                            break;
                        }
                        await Task.Delay(300).ConfigureAwait(false);
                    }
                }

                if (scmRunning)
                {
                    log($"Запущена служба zapret ({strategyName}{(isV2 ? ", winws2" : string.Empty)})", LogLevel.Success);
                    ZapretStatusSnapshot snap = await GetStatusesAsync(log).ConfigureAwait(false);
                    onStatusUpdate?.Invoke(snap);
                    return snap;
                }
            }

            StartDirectWinwsProcess(winwsExe, argsList, log, onStatusUpdate);

            bool started = false;
            int[] startPollDelays = [20, 35, 50, 75, 100, 120];
            foreach (int delayMs in startPollDelays)
            {
                await Task.Delay(delayMs).ConfigureAwait(false);
                if (IsManagedChildRunning || HasRunningWinwsProcess())
                {
                    started = true;
                    break;
                }
            }

            if (started)
            {
                log($"Процесс {engineName} запущен", LogLevel.Success);
            }
            else
            {
                log($"Не удалось запустить {engineName} (проверьте права администратора или антивирус)", LogLevel.Error);
            }

            ZapretStatusSnapshot finalSnap = await GetStatusesAsync(log).ConfigureAwait(false);
            onStatusUpdate?.Invoke(finalSnap);
            return finalSnap;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<ZapretStatusSnapshot> StopServiceAsync(bool silent, Action<string, LogLevel> log)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopServiceCoreAsync(silent, log).ConfigureAwait(false);
            return await GetStatusesAsync(log).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<ZapretStatusSnapshot> DeleteServicesAsync(Action<string, LogLevel> log)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            log("Удаление служб zapret и драйверов WinDivert...", LogLevel.Info);
            await StopServiceCoreAsync(silent: true, log).ConfigureAwait(false);

            string[] targets = [ServiceName, "zapret2", "zapret-discord-youtube", "winws", "winws2", "WinDivert", "WinDivert14", "WinDivert64", "Monkey"];
            bool nativeOk = DeleteServicesNative(targets);
            if (!nativeOk)
            {
                await Task.WhenAll(
                    ProcessRunner.RunHiddenAsync("sc.exe", $"delete {ServiceName}", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete zapret2", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete zapret-discord-youtube", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete winws", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete winws2", 2000),
                    ProcessRunner.RunHiddenAsync("net.exe", "stop WinDivert", 2000),
                    ProcessRunner.RunHiddenAsync("net.exe", "stop WinDivert14", 2000),
                    ProcessRunner.RunHiddenAsync("net.exe", "stop WinDivert64", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete WinDivert", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete WinDivert14", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete WinDivert64", 2000),
                    ProcessRunner.RunHiddenAsync("sc.exe", "delete Monkey", 2000)).ConfigureAwait(false);
            }

            log("Службы winws и драйвер WinDivert выгружены из системы", LogLevel.Warning);
            return await GetStatusesAsync(log).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<bool> ApplyQuicFirewallRuleAsync(bool disable, Action<string, LogLevel>? log = null)
    {
        try
        {
            await ProcessRunner.RunHiddenAsync(
                "netsh.exe",
                $"advfirewall firewall delete rule name=\"{QuicFirewallRuleName}\"",
                3500).ConfigureAwait(false);

            if (disable)
            {
                CommandResult add = await ProcessRunner.RunHiddenAsync(
                    "netsh.exe",
                    $"advfirewall firewall add rule name=\"{QuicFirewallRuleName}\" dir=out action=block protocol=UDP remoteport=443",
                    3500).ConfigureAwait(false);

                if (add.Ok)
                {
                    _quicRuleApplied = true;
                }
                return add.Ok;
            }

            _quicRuleApplied = false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ForeignZapretInfo> CheckForeignZapretAsync()
    {
        string ourWinwsFull = NormalizePathSafe(AppPaths.WinwsExePath);
        string ourWinws2Full = NormalizePathSafe(AppPaths.Winws2ExePath);

        bool IsOurEnginePath(string normalized) =>
            string.Equals(normalized, ourWinwsFull, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, ourWinws2Full, StringComparison.OrdinalIgnoreCase);

        int managedPid = -1;
        lock (_procLock)
        {
            if (_winwsChild != null && !_winwsChild.HasExited)
            {
                managedPid = _winwsChild.Id;
            }
        }

        // 1. Inspect running winws.exe and winws2.exe processes first
        Process[] procs = GetRunningWinwsProcesses();
        try
        {
            foreach (Process p in procs)
            {
                if (p.Id == managedPid)
                {
                    continue;
                }

                string? exePath = TryGetProcessExecutablePath(p);
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    string normalized = NormalizePathSafe(exePath);
                    if (!IsOurEnginePath(normalized))
                    {
                        return new ForeignZapretInfo(true, exePath, false);
                    }
                }
            }
        }
        finally
        {
            foreach (Process p in procs) p.Dispose();
        }

        // 2. Inspect installed Windows services (zapret / zapret2 / zapret-discord-youtube / winws / winws2)
        string[] svcNames = ["zapret", "zapret2", "zapret-discord-youtube", "winws", "winws2", "zapret-discord"];
        foreach (string svcName in svcNames)
        {
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svcName}");
                string? imagePath = key?.GetValue("ImagePath")?.ToString();
                string? exePath = ExtractExePathFromImagePath(imagePath);
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    continue;
                }

                string normalized = NormalizePathSafe(exePath);
                if (IsOurEnginePath(normalized))
                {
                    continue;
                }

                CommandResult q = await ProcessRunner.RunHiddenAsync("sc.exe", $"query {svcName}", 1800).ConfigureAwait(false);
                bool svcRunning = q.StdOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ||
                                  q.StdOut.Contains("START_PENDING", StringComparison.OrdinalIgnoreCase);

                if (svcRunning || File.Exists(exePath))
                {
                    return new ForeignZapretInfo(true, exePath, true);
                }
            }
            catch
            {
            }
        }

        return new ForeignZapretInfo(false, string.Empty, false);
    }

    public async Task<bool> TakeoverForeignZapretAsync(Action<string, LogLevel> log)
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            log("Перехват управления у стороннего Zapret...", LogLevel.Info);

            await Task.WhenAll(
                ProcessRunner.RunHiddenAsync("net.exe", "stop zapret", 3500),
                ProcessRunner.RunHiddenAsync("net.exe", "stop zapret2", 2500),
                ProcessRunner.RunHiddenAsync("net.exe", "stop zapret-discord-youtube", 2500),
                ProcessRunner.RunHiddenAsync("net.exe", "stop winws", 2500),
                ProcessRunner.RunHiddenAsync("net.exe", "stop winws2", 2500),
                ProcessRunner.RunHiddenAsync("sc.exe", "stop WinDivert", 2500),
                ProcessRunner.RunHiddenAsync("sc.exe", "stop WinDivert14", 2500),
                ProcessRunner.RunHiddenAsync("sc.exe", "stop WinDivert64", 2500)).ConfigureAwait(false);

            await Task.WhenAll(
                ProcessRunner.RunHiddenAsync("taskkill.exe", "/F /IM winws.exe /T", 2500),
                ProcessRunner.RunHiddenAsync("taskkill.exe", "/F /IM winws2.exe /T", 2500)).ConfigureAwait(false);

            await Task.WhenAll(
                ProcessRunner.RunHiddenAsync("sc.exe", "delete zapret", 2500),
                ProcessRunner.RunHiddenAsync("sc.exe", "delete zapret2", 2500),
                ProcessRunner.RunHiddenAsync("sc.exe", "delete zapret-discord-youtube", 2500),
                ProcessRunner.RunHiddenAsync("sc.exe", "delete winws", 2500),
                ProcessRunner.RunHiddenAsync("sc.exe", "delete winws2", 2500)).ConfigureAwait(false);

            for (int i = 0; i < 15; i++)
            {
                if (!HasRunningWinwsProcess())
                {
                    break;
                }
                await Task.Delay(100).ConfigureAwait(false);
            }

            log("Сторонний Zapret остановлен, управление передано Zapret FK", LogLevel.Success);
            return true;
        }
        catch (Exception ex)
        {
            log($"Не удалось перехватить управление Zapret: {ex.Message}", LogLevel.Error);
            return false;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public static async Task<(bool Active, string Reason)> DetectVpnConflictAsync()
    {
        try
        {
            // 1. Check Windows system proxy & PAC auto-config URL
            try
            {
                using RegistryKey? internetSettings = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
                if (internetSettings != null)
                {
                    object? enabledObj = internetSettings.GetValue("ProxyEnable");
                    if (enabledObj is int enabled && enabled == 1)
                    {
                        string server = internetSettings.GetValue("ProxyServer")?.ToString()?.Trim() ?? string.Empty;
                        return (true, string.IsNullOrEmpty(server)
                            ? "Системный VPN/Прокси"
                            : $"Системный VPN/Прокси {server}");
                    }

                    string autoUrl = internetSettings.GetValue("AutoConfigURL")?.ToString()?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(autoUrl))
                    {
                        return (true, "Системный PAC-прокси");
                    }
                }
            }
            catch
            {
            }

            // 2. Check known VPN client processes case-insensitively
            string? runningVpnProc = null;
            Process[] allProcs = Process.GetProcesses();
            try
            {
                foreach (Process p in allProcs)
                {
                    string pn = p.ProcessName;
                    if (pn.StartsWith("WireGuardTunnel", StringComparison.OrdinalIgnoreCase) ||
                        pn.StartsWith("Amnezia", StringComparison.OrdinalIgnoreCase))
                    {
                        runningVpnProc = pn;
                        break;
                    }

                    if (VpnProcessNames.Contains(pn, StringComparer.OrdinalIgnoreCase))
                    {
                        runningVpnProc = pn;
                        break;
                    }
                }
            }
            finally
            {
                foreach (Process p in allProcs) p.Dispose();
            }

            // 3. Inspect active virtual tunnel network adapters (excluding non-VPN hypervisor NICs)
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                string combinedName = $"{nic.Name} {nic.Description}";
                if (NonVpnVirtualAdapterRegex.IsMatch(combinedName) || !TunnelAdapterRegex.IsMatch(combinedName))
                {
                    continue;
                }

                bool hasRealIp = nic.GetIPProperties().UnicastAddresses.Any(u =>
                {
                    if (IPAddress.IsLoopback(u.Address)) return false;
                    string ipStr = u.Address.ToString();
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        return !ipStr.StartsWith("169.254.", StringComparison.Ordinal);
                    }
                    if (u.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        return !ipStr.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase);
                    }
                    return false;
                });

                if (hasRealIp)
                {
                    return (true, ClassifyVpnAdapterLabel(combinedName, nic.Name));
                }
            }

            if (runningVpnProc != null)
            {
                return (true, runningVpnProc);
            }
        }
        catch
        {
        }

        await Task.CompletedTask;
        return (false, string.Empty);
    }

    public static async Task<bool> DisableVpnAsync(Action<string, LogLevel> log)
    {
        log("[VPN] Отключение стороннего VPN и сброс системного прокси...", LogLevel.Info);
        try
        {
            string[] knownServices = ["HappService", "AmneziaVPN-service", "AmneziaWG", "CloudflareWARP"];
            foreach (string svc in knownServices)
            {
                await ProcessRunner.RunHiddenAsync("net.exe", $"stop {svc} /y", 2500).ConfigureAwait(false);
            }

            try
            {
                using RegistryKey? servicesRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
                if (servicesRoot != null)
                {
                    foreach (string subName in servicesRoot.GetSubKeyNames())
                    {
                        if (subName.StartsWith("WireGuardTunnel$", StringComparison.OrdinalIgnoreCase) ||
                            subName.StartsWith("AmneziaWGTunnel$", StringComparison.OrdinalIgnoreCase))
                        {
                            await ProcessRunner.RunHiddenAsync("sc.exe", $"stop \"{subName}\"", 2500).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch
            {
            }

            try
            {
                using RegistryKey? key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: true);
                key?.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                key?.DeleteValue("AutoConfigURL", throwOnMissingValue: false);
            }
            catch
            {
            }

            Process[] allProcs = Process.GetProcesses();
            try
            {
                foreach (Process p in allProcs)
                {
                    string pn = p.ProcessName;
                    if (pn.StartsWith("WireGuardTunnel", StringComparison.OrdinalIgnoreCase) ||
                        pn.StartsWith("Amnezia", StringComparison.OrdinalIgnoreCase) ||
                        VpnProcessNames.Contains(pn, StringComparer.OrdinalIgnoreCase))
                    {
                        try { p.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
            finally
            {
                foreach (Process p in allProcs) p.Dispose();
            }

            await DnsService.FlushDnsAsync().ConfigureAwait(false);
            log("Конфликтующие VPN-адаптеры и системный прокси отключены", LogLevel.Success);
            return true;
        }
        catch (Exception ex)
        {
            log($"Ошибка при отключении VPN: {ex.Message}", LogLevel.Error);
            return false;
        }
    }

    public async Task<StrategyBenchmarkOutcome> RunAutoSelectBenchmarkAsync(
        IReadOnlyList<string> candidates,
        int gameFilterIndex,
        int ipSetFilterIndex,
        bool includeDpi16To20KbSuite,
        bool wasRunningBefore,
        string previousStrategy,
        bool autostartWinws,
        bool flushDnsOnStart,
        bool disableQuic,
        Action<string, double> onProgress,
        Action<string, LogLevel> log,
        CancellationToken ct = default)
    {
        if (!AppPaths.HasAnyWinwsEngine)
        {
            const string msg = "Файл winws2.exe / winws.exe не найден в папке bin — проверьте установку компонентов";
            log(msg, LogLevel.Error);
            return new StrategyBenchmarkOutcome(false, previousStrategy, 0, 0, 4, 0, 4, false, false, msg);
        }

        if (!ProcessRunner.IsAdministrator())
        {
            const string msg = "Для перебора стратегий требуются права администратора (winws / WinDivert)";
            log(msg, LogLevel.Error);
            return new StrategyBenchmarkOutcome(false, previousStrategy, 0, 0, 4, 0, 4, false, false, msg);
        }

        string bestPreset = previousStrategy;
        int bestScore = int.MinValue;
        StrategyBenchmarkResult bestMetrics = default;

        await SystemNetworkService.EnsureTcpTimestampsAsync(log).ConfigureAwait(false);

        // Full suite (mode 2 = any) allows hyperion-cs TCP 16-20 KB DPI checkers to traverse winws
        int effectiveIpsetForProbe = includeDpi16To20KbSuite ? 2 : ipSetFilterIndex;

        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string preset = candidates[i];
                double startPct = 6.0 + (i / (double)candidates.Count) * 86.0;
                onProgress($"Проверка {preset}... ({i + 1}/{candidates.Count})", Math.Round(startPct, 1));

                await StopServiceAsync(silent: true, log).ConfigureAwait(false);
                (string presetExe, List<string> argsList, _) = BuildWinwsLaunch(preset, gameFilterIndex, effectiveIpsetForProbe);
                if (argsList.Count > 0 && File.Exists(presetExe))
                {
                    StartDirectWinwsProcess(
                        presetExe,
                        argsList,
                        (m, l) =>
                        {
                            if (l == LogLevel.Error)
                            {
                                log($"[{preset} {Path.GetFileNameWithoutExtension(presetExe)}] {m}", l);
                            }
                        });
                    await Task.Delay(650, ct).ConfigureAwait(false);
                }

                StrategyBenchmarkResult res = await DiagnosticsService
                    .EvaluateStrategyAsync(includeDpi16To20KbSuite, ct)
                    .ConfigureAwait(false);

                // Prefer maximum reachable Discord+YouTube nodes, TLS 1.3 & 16-20KB health; tie-break by lowest latency
                int tieBonus = string.Equals(NormalizeStrategyName(preset), "general ALT11", StringComparison.Ordinal) ? 2 : 0;
                int score = res.Score + tieBonus;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestPreset = preset;
                    bestMetrics = res;
                }

                string dpiTag = includeDpi16To20KbSuite ? (res.Dpi16To20KbOk ? " · DPI OK" : " · DPI 16-20KB блок") : string.Empty;
                string sslTag = res.HasSslHijack ? " · SSL!" : string.Empty;
                string pingStr = res.AvgMs > 0 ? $"{res.AvgMs} мс" : "таймаут";
                string summary = $"DC {res.DiscordOk}/{res.DiscordTotal} · YT {res.YouTubeOk}/{res.YouTubeTotal}{dpiTag}{sslTag} · {pingStr}";

                double endPct = 6.0 + ((i + 1) / (double)candidates.Count) * 86.0;
                onProgress($"Проверка {preset}... ({i + 1}/{candidates.Count}) — {summary}", Math.Round(endPct, 1));

                LogLevel lvl = (res.DiscordOk == res.DiscordTotal && res.YouTubeOk == res.YouTubeTotal && (!includeDpi16To20KbSuite || res.Dpi16To20KbOk))
                    ? LogLevel.Success
                    : (res.DiscordOk + res.YouTubeOk > 0 ? LogLevel.Info : LogLevel.Warning);
                log($"[{preset}] {summary}", lvl);
            }
        }
        finally
        {
            await StopServiceAsync(silent: true, log).ConfigureAwait(false);
            bool anyReachableAfterRun = bestMetrics.DiscordOk + bestMetrics.YouTubeOk > 0;
            string restorePreset = anyReachableAfterRun ? bestPreset : previousStrategy;

            if (wasRunningBefore)
            {
                await StartServiceAsync(
                    restorePreset,
                    gameFilterIndex,
                    ipSetFilterIndex,
                    autostartWinws,
                    flushDnsOnStart,
                    disableQuic,
                    log).ConfigureAwait(false);
            }
            else
            {
                // Restore user's chosen IPSet filter mode cleanly after benchmark completes
                ApplyIpsetFilterMode(ipSetFilterIndex);
            }
        }

        bool anyReachable = bestMetrics.DiscordOk + bestMetrics.YouTubeOk > 0;
        return new StrategyBenchmarkOutcome(
            Completed: true,
            BestPreset: anyReachable ? bestPreset : previousStrategy,
            BestPingMs: bestMetrics.AvgMs,
            DiscordOk: bestMetrics.DiscordOk,
            DiscordTotal: bestMetrics.DiscordTotal,
            YouTubeOk: bestMetrics.YouTubeOk,
            YouTubeTotal: bestMetrics.YouTubeTotal,
            Dpi16To20KbOk: bestMetrics.Dpi16To20KbOk,
            HasAnyReachable: anyReachable,
            FailureReason: string.Empty);
    }

    public async Task RunSilentDoctorAsync(bool disableQuic, Action<string, LogLevel> log)
    {
        if (_isSilentDoctorRunning)
        {
            return;
        }
        _isSilentDoctorRunning = true;

        try
        {
            Process[] winwsProcs = GetRunningWinwsProcesses();
            try
            {
                if (!IsManagedChildRunning && winwsProcs.Length > 1)
                {
                    CommandResult scZapret = await ProcessRunner.RunHiddenAsync("sc.exe", "query zapret", 2000).ConfigureAwait(false);
                    if (!scZapret.StdOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                    {
                        log($"Обнаружено {winwsProcs.Length} зависших процессов winws. Очистка дублей...", LogLevel.Warning);
                        foreach (Process p in winwsProcs)
                        {
                            try { p.Kill(entireProcessTree: false); } catch { }
                        }
                    }
                }
            }
            finally
            {
                foreach (Process p in winwsProcs) p.Dispose();
            }

            if (disableQuic)
            {
                CommandResult fwRes = await ProcessRunner.RunHiddenAsync(
                    "netsh.exe",
                    $"advfirewall firewall show rule name=\"{QuicFirewallRuleName}\"",
                    2500).ConfigureAwait(false);
                if (!fwRes.Ok || !fwRes.StdOut.Contains(QuicFirewallRuleName, StringComparison.Ordinal))
                {
                    await ApplyQuicFirewallRuleAsync(true, log).ConfigureAwait(false);
                }
            }

            await DnsService.FlushDnsAsync().ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            _isSilentDoctorRunning = false;
        }
    }

    public void StopManagedChildOnExit()
    {
        lock (_procLock)
        {
            _intentionalStop = true;
            if (_winwsChild != null)
            {
                try
                {
                    if (!_winwsChild.HasExited)
                    {
                        _winwsChild.Kill(entireProcessTree: false);
                    }
                }
                catch
                {
                }
                _winwsChild.Dispose();
                _winwsChild = null;
            }
        }
    }

    private async Task StopServiceCoreAsync(bool silent, Action<string, LogLevel> log)
    {
        if (!silent)
        {
            log("Остановка службы zapret и процесса winws...", LogLevel.Info);
        }

        StopManagedChildOnExit();

        (bool hadRunningSvc, bool allStopped) = StopServicesNative(
            ServiceName, "zapret2", "zapret-discord-youtube", "winws", "winws2");
        if (!allStopped)
        {
            await Task.WhenAll(
                ProcessRunner.RunHiddenAsync("net.exe", "stop zapret", 2500),
                ProcessRunner.RunHiddenAsync("net.exe", "stop zapret2", 2000),
                ProcessRunner.RunHiddenAsync("net.exe", "stop zapret-discord-youtube", 2000),
                ProcessRunner.RunHiddenAsync("net.exe", "stop winws", 2000),
                ProcessRunner.RunHiddenAsync("net.exe", "stop winws2", 2000)).ConfigureAwait(false);
        }
        else if (hadRunningSvc)
        {
            await Task.Delay(35).ConfigureAwait(false);
        }

        foreach (Process p in GetRunningWinwsProcesses())
        {
            try { p.Kill(entireProcessTree: false); } catch { }
            p.Dispose();
        }

        if (HasRunningWinwsProcess())
        {
            await Task.WhenAll(
                ProcessRunner.RunHiddenAsync("taskkill.exe", "/F /IM winws.exe /T", 2000),
                ProcessRunner.RunHiddenAsync("taskkill.exe", "/F /IM winws2.exe /T", 2000)).ConfigureAwait(false);

            for (int i = 0; i < 12; i++)
            {
                if (!HasRunningWinwsProcess())
                {
                    break;
                }
                await Task.Delay(25).ConfigureAwait(false);
            }
        }

        if (!silent)
        {
            log("Служба и процесс winws остановлены", LogLevel.Warning);
        }
    }

    private void StartDirectWinwsProcess(
        string winwsExe,
        List<string> argsList,
        Action<string, LogLevel> log,
        Action<ZapretStatusSnapshot>? onStatusUpdate = null)
    {
        lock (_procLock)
        {
            _intentionalStop = false;
            var psi = new ProcessStartInfo(winwsExe)
            {
                WorkingDirectory = AppPaths.BinDir,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (string arg in argsList)
            {
                psi.ArgumentList.Add(arg);
            }

            string currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            psi.EnvironmentVariables["PATH"] = AppPaths.BinDir + ";" + currentPath;

            var child = new Process { StartInfo = psi, EnableRaisingEvents = true };
            child.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    string line = e.Data.Trim();
                    if (WinwsErrorHintRegex.IsMatch(line) && !WinwsNoiseLineRegex.IsMatch(line))
                    {
                        log(line, LogLevel.Info);
                    }
                }
            };
            child.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    string line = e.Data.Trim();
                    if (!WinwsNoiseLineRegex.IsMatch(line))
                    {
                        log(line, WinwsErrorHintRegex.IsMatch(line) ? LogLevel.Error : LogLevel.Warning);
                    }
                }
            };
            child.Exited += (_, _) =>
            {
                int exitCode = 0;
                try { exitCode = child.ExitCode; } catch { }
                bool intentional = _intentionalStop;
                lock (_procLock)
                {
                    if (ReferenceEquals(_winwsChild, child))
                    {
                        _winwsChild = null;
                    }
                }
                if (!intentional && exitCode != 0)
                {
                    log($"Процесс winws.exe завершился (код: {exitCode})", LogLevel.Warning);
                }
                if (onStatusUpdate != null)
                {
                    _ = Task.Run(async () =>
                    {
                        ZapretStatusSnapshot s = await GetStatusesAsync(log).ConfigureAwait(false);
                        onStatusUpdate(s);
                    });
                }
                child.Dispose();
            };

            if (child.Start())
            {
                child.BeginOutputReadLine();
                child.BeginErrorReadLine();
                _winwsChild = child;
            }
        }
    }

    private static string NormalizePathSafe(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\');
        }
        catch
        {
            return path.Trim().Trim('"').TrimEnd('\\');
        }
    }

    private static string? ExtractExePathFromImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        string trimmed = imagePath.Trim();
        if (trimmed.StartsWith("\\??\\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }

        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
            {
                return trimmed[1..endQuote];
            }
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx >= 0)
        {
            return trimmed[..(exeIdx + 4)];
        }

        return null;
    }

    private static string? ReadInstalledServiceStrategy()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(ServiceRegistrySubKey);
            return key?.GetValue("zapret-discord-youtube")?.ToString()?.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ParseCommandLine(string cmd)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < cmd.Length; i++)
        {
            char ch = cmd[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            args.Add(current.ToString());
        }

        return args;
    }

    private static string FormatArgsForService(IReadOnlyList<string> argsList)
    {
        var formatted = new string[argsList.Count];
        for (int i = 0; i < argsList.Count; i++)
        {
            string arg = argsList[i];
            int eqIdx = arg.IndexOf('=');
            if (eqIdx != -1)
            {
                string key = arg[..(eqIdx + 1)];
                string val = arg[(eqIdx + 1)..];
                formatted[i] = val.Contains(' ') ? $"{key}\\\"{val}\\\"" : arg;
            }
            else
            {
                formatted[i] = arg.Contains(' ') ? $"\\\"{arg}\\\"" : arg;
            }
        }
        return string.Join(' ', formatted);
    }

    private static string ClassifyVpnAdapterLabel(string combinedName, string adapterName)
    {
        if (combinedName.Contains("happ", StringComparison.OrdinalIgnoreCase)) return "Happ VPN";
        if (combinedName.Contains("wireguard", StringComparison.OrdinalIgnoreCase)) return "WireGuard";
        if (combinedName.Contains("tailscale", StringComparison.OrdinalIgnoreCase)) return "Tailscale";
        if (combinedName.Contains("amnezia", StringComparison.OrdinalIgnoreCase)) return "Amnezia VPN";
        if (combinedName.Contains("warp", StringComparison.OrdinalIgnoreCase)) return "Cloudflare WARP";
        if (combinedName.Contains("outline", StringComparison.OrdinalIgnoreCase)) return "Outline VPN";
        if (combinedName.Contains("sockstunnel", StringComparison.OrdinalIgnoreCase)) return "SocksTunnel";
        if (combinedName.Contains("tap", StringComparison.OrdinalIgnoreCase)) return "OpenVPN / TAP";
        if (combinedName.Contains("wintun", StringComparison.OrdinalIgnoreCase)) return "Wintun Tunnel";
        if (combinedName.Contains("nord", StringComparison.OrdinalIgnoreCase)) return "NordVPN";
        if (combinedName.Contains("proton", StringComparison.OrdinalIgnoreCase)) return "Proton VPN";
        if (combinedName.Contains("mullvad", StringComparison.OrdinalIgnoreCase)) return "Mullvad";
        if (combinedName.Contains("xray", StringComparison.OrdinalIgnoreCase)) return "Xray VPN";
        if (combinedName.Contains("clash", StringComparison.OrdinalIgnoreCase)) return "Clash";
        if (combinedName.Contains("sing-box", StringComparison.OrdinalIgnoreCase)) return "Sing-box";
        return string.IsNullOrWhiteSpace(adapterName) ? "VPN Туннель" : adapterName;
    }

    private static string? TryGetProcessExecutablePath(Process proc)
    {
        try
        {
            return proc.MainModule?.FileName;
        }
        catch
        {
        }

        const uint ProcessQueryLimitedInformation = 0x1000;
        IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
        if (hProc == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var sb = new StringBuilder(512);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(hProc, 0, sb, ref size) ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
