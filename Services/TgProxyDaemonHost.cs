using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

/// <summary>
/// Standalone background host for TgWsProxyService (--tg-proxy-daemon).
/// Runs completely headless (no WinUI, no window, no tray icon) so Telegram proxy
/// keeps running independently after Zapret FK GUI closes.
/// </summary>
public static class TgProxyDaemonHost
{
    public const string PipeName = "ZapretFK_TgProxyDaemon_Pipe";
    public const string DaemonMutexName = @"Local\ZapretFK_TgProxyDaemon_Mutex";

    public static string ConfigFilePath => Path.Combine(SettingsService.SettingsDirectoryPath, "tg-proxy-daemon.json");
    public static string PidFilePath => Path.Combine(SettingsService.SettingsDirectoryPath, "tg-proxy-daemon.pid");

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    public static void Run()
    {
        using var mutex = new Mutex(initiallyOwned: true, DaemonMutexName, out bool isOwner);
        if (!isOwner)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(SettingsService.SettingsDirectoryPath);
            File.WriteAllText(PidFilePath, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        }
        catch
        {
        }

        var shutdownCts = new CancellationTokenSource();
        var service = new TgWsProxyService();
        var logRing = new Queue<(long Seq, LogLevel Level, string Message)>(64);
        long logSeq = 0;
        var logLock = new object();
        string? lastError = null;

        void RecordDaemonLog(string msg, LogLevel level)
        {
            if (string.IsNullOrWhiteSpace(msg))
            {
                return;
            }
            lock (logLock)
            {
                long seq = ++logSeq;
                if (logRing.Count >= 40)
                {
                    logRing.Dequeue();
                }
                logRing.Enqueue((seq, level, msg));
            }
        }

        TgProxyConfig cfg = ReadConfig();
        bool started = service.StartAsync(cfg, RecordDaemonLog).GetAwaiter().GetResult();
        if (!started)
        {
            lastError = service.LastStartFailureReason ?? "Не удалось запустить Telegram прокси";
        }

        // Trim initial JIT working set so background daemon stays tiny (~10 MB)
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500).ConfigureAwait(false);
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
                EmptyWorkingSet(Process.GetCurrentProcess().Handle);
            }
            catch
            {
            }
        });

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdownCts.Cancel();
        };

        var pipeTask = Task.Run(async () =>
        {
            while (!shutdownCts.IsCancellationRequested)
            {
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = CreateAccessiblePipeServer();
                    await pipe.WaitForConnectionAsync(shutdownCts.Token).ConfigureAwait(false);
                    NamedPipeServerStream accepted = pipe;
                    pipe = null;
                    _ = Task.Run(() => HandlePipeClientAsync(accepted));
                }
                catch (OperationCanceledException)
                {
                    try { pipe?.Dispose(); } catch { }
                    break;
                }
                catch
                {
                    try { pipe?.Dispose(); } catch { }
                    try { await Task.Delay(50, shutdownCts.Token).ConfigureAwait(false); } catch { break; }
                }
            }
        }, shutdownCts.Token);

        async Task HandlePipeClientAsync(NamedPipeServerStream clientPipe)
        {
            using (clientPipe)
            {
                try
                {
                    using var reader = new StreamReader(clientPipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
                    using var writer = new StreamWriter(clientPipe, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true) { AutoFlush = true };

                    using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownCts.Token);
                    readTimeoutCts.CancelAfter(1500);
                    string? line = await reader.ReadLineAsync(readTimeoutCts.Token).ConfigureAwait(false);
                    string cmd = (line ?? string.Empty).Trim();
                    if (cmd.Length > 256)
                    {
                        await writer.WriteLineAsync("ERR|Command too long").ConfigureAwait(false);
                        return;
                    }

                    if (cmd.Equals("STATS", StringComparison.OrdinalIgnoreCase))
                    {
                        TgProxyStatsSnapshot s = service.GetStats();
                        string errEncoded = Uri.EscapeDataString(lastError ?? string.Empty);
                        string hostEncoded = Uri.EscapeDataString(s.Host ?? "127.0.0.1");
                        await writer.WriteLineAsync(
                            $"OK|{(s.IsRunning ? 1 : 0)}|{hostEncoded}|{s.Port}|{s.ConnectionsActive}|{s.ConnectionsTotal}|{s.BytesUp}|{s.BytesDown}|{errEncoded}")
                            .ConfigureAwait(false);
                    }
                    else if (cmd.StartsWith("LOGS:", StringComparison.OrdinalIgnoreCase))
                    {
                        long.TryParse(cmd.AsSpan(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out long afterSeq);
                        var sb = new StringBuilder();
                        lock (logLock)
                        {
                            foreach (var item in logRing)
                            {
                                if (item.Seq > afterSeq)
                                {
                                    sb.Append(item.Seq)
                                      .Append('\t')
                                      .Append((int)item.Level)
                                      .Append('\t')
                                      .Append(Uri.EscapeDataString(item.Message))
                                      .Append('\n');
                                }
                            }
                        }
                        await writer.WriteLineAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(sb.ToString()))).ConfigureAwait(false);
                    }
                    else if (cmd.Equals("RESTART", StringComparison.OrdinalIgnoreCase))
                    {
                        TgProxyConfig nextCfg = ReadConfig();
                        await service.StopAsync(silent: true, RecordDaemonLog).ConfigureAwait(false);
                        bool ok = await service.StartAsync(nextCfg, RecordDaemonLog).ConfigureAwait(false);
                        lastError = ok ? null : (service.LastStartFailureReason ?? "Ошибка перезапуска Telegram прокси");
                        await writer.WriteLineAsync(ok ? "OK" : $"ERR|{lastError}").ConfigureAwait(false);
                    }
                    else if (cmd.Equals("STOP", StringComparison.OrdinalIgnoreCase))
                    {
                        await service.StopAsync(silent: false, RecordDaemonLog).ConfigureAwait(false);
                        await writer.WriteLineAsync("OK").ConfigureAwait(false);
                        shutdownCts.Cancel();
                    }
                    else
                    {
                        await writer.WriteLineAsync("ERR|Unknown command").ConfigureAwait(false);
                    }
                }
                catch
                {
                }
            }
        }

        try
        {
            WaitHandle.WaitAny(new[] { shutdownCts.Token.WaitHandle });
        }
        catch
        {
        }

        try { service.Dispose(); } catch { }
        try { pipeTask.Wait(800); } catch { }
        try
        {
            if (File.Exists(PidFilePath))
            {
                File.Delete(PidFilePath);
            }
        }
        catch
        {
        }
    }

    private static NamedPipeServerStream CreateAccessiblePipeServer()
    {
        try
        {
            var security = new PipeSecurity();
            var userSid = WindowsIdentity.GetCurrent().User;
            if (userSid != null)
            {
                security.AddAccessRule(new PipeAccessRule(userSid, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
            var authSid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            security.AddAccessRule(new PipeAccessRule(authSid, PipeAccessRights.ReadWrite, AccessControlType.Allow));

            return NamedPipeServerStreamAcl.Create(
                PipeName,
                PipeDirection.InOut,
                8,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                0,
                security);
        }
        catch
        {
            return new NamedPipeServerStream(
                PipeName,
                PipeDirection.InOut,
                8,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);
        }
    }

    public static void WriteConfig(TgProxyConfig cfg)
    {
        Directory.CreateDirectory(SettingsService.SettingsDirectoryPath);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("host", cfg.Host);
            w.WriteNumber("port", cfg.Port);
            w.WriteString("secret", cfg.Secret);
            w.WriteString("dcIps", cfg.DcIps);
            w.WriteNumber("poolSize", cfg.PoolSize);
            w.WriteNumber("bufferKb", cfg.BufferKb);
            w.WriteBoolean("cfProxyFallback", cfg.CfProxyFallback);
            w.WriteString("cfDomains", cfg.CfDomains);
            w.WriteString("workerDomains", cfg.WorkerDomains);
            w.WriteString("fakeTlsDomain", cfg.FakeTlsDomain);
            w.WriteBoolean("forceTestDc", cfg.ForceTestDc);
            w.WriteBoolean("proxyProtocol", cfg.ProxyProtocol);
            w.WriteBoolean("noSecure", cfg.NoSecure);
            w.WriteBoolean("noDirect", cfg.NoDirect);
            w.WriteEndObject();
        }
        string tmp = ConfigFilePath + ".tmp";
        File.WriteAllBytes(tmp, ms.ToArray());
        File.Move(tmp, ConfigFilePath, overwrite: true);
    }

    private static TgProxyConfig ReadConfig()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                byte[] bytes = File.ReadAllBytes(ConfigFilePath);
                using JsonDocument doc = JsonDocument.Parse(bytes);
                JsonElement r = doc.RootElement;
                return new TgProxyConfig
                {
                    Host = ReadStr(r, "host", "127.0.0.1"),
                    Port = ReadInt(r, "port", 1443),
                    Secret = ReadStr(r, "secret", "fbe0ef2d648014f07fb6f0e41aa2ec03"),
                    DcIps = ReadStr(r, "dcIps", "2:149.154.167.220, 4:149.154.167.220"),
                    PoolSize = ReadInt(r, "poolSize", 4),
                    BufferKb = ReadInt(r, "bufferKb", 256),
                    CfProxyFallback = ReadBool(r, "cfProxyFallback", true),
                    CfDomains = ReadStr(r, "cfDomains", string.Empty),
                    WorkerDomains = ReadStr(r, "workerDomains", string.Empty),
                    FakeTlsDomain = ReadStr(r, "fakeTlsDomain", string.Empty),
                    ForceTestDc = ReadBool(r, "forceTestDc", false),
                    ProxyProtocol = ReadBool(r, "proxyProtocol", false),
                    NoSecure = ReadBool(r, "noSecure", false),
                    NoDirect = ReadBool(r, "noDirect", false)
                };
            }
        }
        catch
        {
        }

        // Fallback: read directly from settings.json if daemon config hasn't been written yet
        try
        {
            if (File.Exists(SettingsService.SettingsFilePath))
            {
                byte[] bytes = File.ReadAllBytes(SettingsService.SettingsFilePath);
                using JsonDocument doc = JsonDocument.Parse(bytes);
                JsonElement r = doc.RootElement;
                return new TgProxyConfig
                {
                    Host = ReadStr(r, "tgHost", "127.0.0.1"),
                    Port = ReadInt(r, "tgPort", 1443),
                    Secret = ReadStr(r, "tgSecret", "fbe0ef2d648014f07fb6f0e41aa2ec03"),
                    DcIps = ReadStr(r, "tgDcIps", "2:149.154.167.220, 4:149.154.167.220"),
                    PoolSize = ReadInt(r, "tgPoolSize", 4),
                    BufferKb = ReadInt(r, "tgBufferKb", 256),
                    CfProxyFallback = ReadBool(r, "tgCfProxyFallback", true),
                    CfDomains = ReadStr(r, "tgCfDomains", string.Empty),
                    WorkerDomains = ReadStr(r, "tgWorkerDomains", string.Empty),
                    FakeTlsDomain = ReadStr(r, "tgFakeTlsDomain", string.Empty),
                    ForceTestDc = ReadBool(r, "tgForceTestDc", false),
                    ProxyProtocol = ReadBool(r, "tgProxyProtocol", false),
                    NoSecure = ReadBool(r, "tgNoSecure", false),
                    NoDirect = ReadBool(r, "tgNoDirect", false)
                };
            }
        }
        catch
        {
        }

        return new TgProxyConfig();
    }

    private static string ReadStr(JsonElement r, string name, string def)
        => r.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? (el.GetString() ?? def) : def;

    private static int ReadInt(JsonElement r, string name, int def)
        => r.TryGetProperty(name, out JsonElement el) && el.TryGetInt32(out int v) ? v : def;

    private static bool ReadBool(JsonElement r, string name, bool def)
        => r.TryGetProperty(name, out JsonElement el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            ? el.GetBoolean()
            : def;
}

public static class TgProxyDaemonClient
{
    private static readonly object InProcLock = new();
    private static TgWsProxyService? _inProcService;
    private static readonly Queue<(long Seq, LogLevel Level, string Message)> InProcLogs = new(64);
    private static long _inProcLogSeq;

    private static void RecordInProcLog(string msg, LogLevel level)
    {
        if (string.IsNullOrWhiteSpace(msg))
        {
            return;
        }
        lock (InProcLock)
        {
            long seq = ++_inProcLogSeq;
            if (InProcLogs.Count >= 40)
            {
                InProcLogs.Dequeue();
            }
            InProcLogs.Enqueue((seq, level, msg));
        }
    }

    private static bool IsInProcRunning()
    {
        lock (InProcLock)
        {
            return _inProcService is { IsRunning: true };
        }
    }

    private static async Task<(bool Ok, string? Error)> StartInProcAsync(TgProxyConfig cfg)
    {
        TgWsProxyService svc;
        lock (InProcLock)
        {
            _inProcService ??= new TgWsProxyService();
            svc = _inProcService;
        }

        await svc.StopAsync(silent: true, RecordInProcLog).ConfigureAwait(false);
        bool ok = await svc.StartAsync(cfg, RecordInProcLog).ConfigureAwait(false);
        if (ok)
        {
            return (true, null);
        }
        return (false, svc.LastStartFailureReason ?? "Не удалось запустить прокси");
    }

    public static bool IsDaemonMutexPresent()
    {
        try
        {
            if (Mutex.TryOpenExisting(TgProxyDaemonHost.DaemonMutexName, out Mutex? m))
            {
                m.Dispose();
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    public static async Task<(bool Reachable, TgProxyStatsSnapshot Stats, string? LastError)> QueryStatsAsync(int timeoutMs = 600)
    {
        if (IsInProcRunning())
        {
            TgWsProxyService? svc;
            lock (InProcLock) { svc = _inProcService; }
            if (svc != null)
            {
                return (true, svc.GetStats(), null);
            }
        }

        string? resp = await SendCommandAsync("STATS", timeoutMs).ConfigureAwait(false);
        if (string.IsNullOrEmpty(resp) || !resp.StartsWith("OK|", StringComparison.Ordinal))
        {
            return (false, new TgProxyStatsSnapshot(false, "127.0.0.1", 1443, 0, 0, 0, 0), null);
        }

        string[] parts = resp.Split('|');
        if (parts.Length < 8)
        {
            return (false, new TgProxyStatsSnapshot(false, "127.0.0.1", 1443, 0, 0, 0, 0), null);
        }

        bool isRunning = parts[1] == "1";
        string host = Uri.UnescapeDataString(parts[2]);
        int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port);
        long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out long connAct);
        long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out long connTot);
        long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out long up);
        long.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out long down);
        string? err = parts.Length >= 9 && !string.IsNullOrEmpty(parts[8]) ? Uri.UnescapeDataString(parts[8]) : null;

        return (true, new TgProxyStatsSnapshot(isRunning, host, port > 0 ? port : 1443, connAct, connTot, up, down), err);
    }

    public static async Task<(long LastSeq, List<(LogLevel Level, string Message)> Entries)> PullLogsAsync(long afterSeq)
    {
        var list = new List<(LogLevel, string)>();
        if (IsInProcRunning())
        {
            long maxInProcSeq = afterSeq;
            lock (InProcLock)
            {
                foreach (var item in InProcLogs)
                {
                    if (item.Seq > afterSeq)
                    {
                        if (item.Seq > maxInProcSeq) maxInProcSeq = item.Seq;
                        list.Add((item.Level, item.Message));
                    }
                }
            }
            return (maxInProcSeq, list);
        }

        string? resp = await SendCommandAsync($"LOGS:{afterSeq}", 600).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(resp))
        {
            return (afterSeq, list);
        }

        long maxSeq = afterSeq;
        try
        {
            string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(resp));
            foreach (string line in decoded.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] cols = line.Split('\t');
                if (cols.Length >= 3 &&
                    long.TryParse(cols[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long seq) &&
                    int.TryParse(cols[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lvlInt))
                {
                    if (seq > maxSeq) maxSeq = seq;
                    list.Add(((LogLevel)lvlInt, Uri.UnescapeDataString(cols[2])));
                }
            }
        }
        catch
        {
        }

        return (maxSeq, list);
    }

    public static async Task<(bool Ok, string? Error)> StartDaemonAsync(TgProxyConfig cfg)
    {
        TgProxyDaemonHost.WriteConfig(cfg);

        var (reachable, stats, err) = await QueryStatsAsync(350).ConfigureAwait(false);
        if (reachable && stats.IsRunning)
        {
            return (true, null);
        }

        if (reachable)
        {
            string? restartResp = await SendCommandAsync("RESTART", 2500).ConfigureAwait(false);
            if (restartResp == "OK")
            {
                return (true, null);
            }
            if (!string.IsNullOrEmpty(restartResp) && restartResp.StartsWith("ERR|", StringComparison.Ordinal))
            {
                return (false, restartResp[4..]);
            }
        }

        string? exePath = Environment.ProcessPath;
        Process? daemonProc = null;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            try
            {
                var psi = new ProcessStartInfo(exePath, "--tg-proxy-daemon")
                {
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                daemonProc = Process.Start(psi);
            }
            catch
            {
                daemonProc = null;
            }
        }

        if (daemonProc != null)
        {
            using (daemonProc)
            {
                for (int i = 0; i < 25; i++)
                {
                    await Task.Delay(150).ConfigureAwait(false);
                    var check = await QueryStatsAsync(400).ConfigureAwait(false);
                    if (check.Reachable)
                    {
                        if (check.Stats.IsRunning)
                        {
                            return (true, null);
                        }
                        if (!string.IsNullOrWhiteSpace(check.LastError))
                        {
                            return (false, check.LastError);
                        }
                    }

                    try
                    {
                        if (daemonProc.HasExited && !IsDaemonMutexPresent())
                        {
                            break;
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        // Seamless in-process fallback if external daemon process was blocked or timed out
        return await StartInProcAsync(cfg).ConfigureAwait(false);
    }

    public static async Task<(bool Ok, string? Error)> RestartDaemonAsync(TgProxyConfig cfg)
    {
        TgProxyDaemonHost.WriteConfig(cfg);
        if (IsInProcRunning())
        {
            return await StartInProcAsync(cfg).ConfigureAwait(false);
        }

        string? resp = await SendCommandAsync("RESTART", 3000).ConfigureAwait(false);
        if (resp == "OK")
        {
            return (true, null);
        }
        if (!string.IsNullOrEmpty(resp) && resp.StartsWith("ERR|", StringComparison.Ordinal))
        {
            return (false, resp[4..]);
        }

        return await StartDaemonAsync(cfg).ConfigureAwait(false);
    }

    public static async Task StopDaemonAsync()
    {
        TgWsProxyService? inProc;
        lock (InProcLock)
        {
            inProc = _inProcService;
        }
        if (inProc != null && inProc.IsRunning)
        {
            await inProc.StopAsync(silent: false, RecordInProcLog).ConfigureAwait(false);
        }

        string? resp = await SendCommandAsync("STOP", 1500).ConfigureAwait(false);
        if (resp == "OK")
        {
            for (int i = 0; i < 15 && IsDaemonMutexPresent(); i++)
            {
                await Task.Delay(80).ConfigureAwait(false);
            }
        }

        if (IsDaemonMutexPresent())
        {
            try
            {
                if (File.Exists(TgProxyDaemonHost.PidFilePath) &&
                    int.TryParse(File.ReadAllText(TgProxyDaemonHost.PidFilePath).Trim(), out int pid))
                {
                    using Process p = Process.GetProcessById(pid);
                    p.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
        }
    }

    private static async Task<string?> SendCommandAsync(string command, int timeoutMs)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", TgProxyDaemonHost.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(timeoutMs).ConfigureAwait(false);
                using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, leaveOpen: true);

                await writer.WriteLineAsync(command).ConfigureAwait(false);
                using var readCts = new CancellationTokenSource(timeoutMs);
                return await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false);
            }
            catch
            {
                if (attempt == 0)
                {
                    await Task.Delay(40).ConfigureAwait(false);
                }
            }
        }

        return null;
    }
}
