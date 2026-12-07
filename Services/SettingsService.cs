using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

/// <summary>
/// Persists and restores user configuration to %LOCALAPPDATA%\ZapretFK\settings.json
/// using trim-safe Utf8JsonWriter and JsonDocument.Parse (no reflection serialization).
/// </summary>
public static class SettingsService
{
    private static readonly object SyncLock = new();

    public static string SettingsDirectoryPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ZapretFK");

    public static string SettingsFilePath { get; } = Path.Combine(SettingsDirectoryPath, "settings.json");

    public static void LoadInto(MainViewModel vm)
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return;
            }

            byte[] bytes;
            lock (SyncLock)
            {
                bytes = File.ReadAllBytes(SettingsFilePath);
            }

            if (bytes.Length == 0)
            {
                return;
            }

            using JsonDocument doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            JsonElement root = doc.RootElement;

            vm.ThemeIndex = Math.Clamp(ReadInt(root, "themeIndex", vm.ThemeIndex), 0, 2);
            vm.LanguageIndex = Math.Clamp(ReadInt(root, "languageIndex", vm.LanguageIndex), 0, 1);

            string strategy = WinwsService.NormalizeStrategyName(ReadString(root, "currentStrategy", vm.CurrentStrategy));
            if (!string.IsNullOrWhiteSpace(strategy) && vm.StrategyPresets.Contains(strategy))
            {
                vm.CurrentStrategy = strategy;
            }

            vm.GameFilterIndex = Math.Clamp(ReadInt(root, "gameFilterIndex", vm.GameFilterIndex), 0, 3);
            vm.IpSetFilterIndex = Math.Clamp(ReadInt(root, "ipSetFilterIndex", vm.IpSetFilterIndex), 0, 2);

            string dnsPresetId = ReadString(root, "currentDnsPresetId", string.Empty);
            ApplySavedDnsPreset(vm, dnsPresetId);

            vm.AutostartWinws = ReadBool(root, "autostartWinws", vm.AutostartWinws);
            vm.AutostartApp = ReadBool(root, "autostartApp", vm.AutostartApp);
            vm.StartMinimized = ReadBool(root, "startMinimized", vm.StartMinimized);
            vm.MinimizeToTrayOnClose = ReadBool(root, "minimizeToTrayOnClose", vm.MinimizeToTrayOnClose);
            vm.AutostartProxy = ReadBool(root, "autostartProxy", vm.AutostartProxy);

            vm.TraySubmenuStrategies = ReadBool(root, "traySubmenuStrategies", vm.TraySubmenuStrategies);
            vm.TraySubmenuGameFilter = ReadBool(root, "traySubmenuGameFilter", vm.TraySubmenuGameFilter);
            vm.TraySubmenuIpsetFilter = ReadBool(root, "traySubmenuIpsetFilter", vm.TraySubmenuIpsetFilter);
            vm.TraySubmenuOpen = ReadBool(root, "traySubmenuOpen", vm.TraySubmenuOpen);
            vm.TrayTools = ReadBool(root, "trayTools", vm.TrayTools);
            vm.TrayQuickSettings = ReadBool(root, "trayQuickSettings", vm.TrayQuickSettings);

            vm.FlushDnsOnStart = ReadBool(root, "flushDnsOnStart", vm.FlushDnsOnStart);
            vm.DisableQuic = ReadBool(root, "disableQuic", vm.DisableQuic);
            vm.AutoSelectFullMode = ReadBool(root, "autoSelectFullMode", vm.AutoSelectFullMode);
            vm.EnableLogging = ReadBool(root, "enableLogging", vm.EnableLogging);
            vm.AutoCheckUpdates = ReadBool(root, "autoCheckUpdates", vm.AutoCheckUpdates);
            vm.AutoInstallUpdates = ReadBool(root, "autoInstallUpdates", vm.AutoInstallUpdates);
            vm.HardwareAcceleration = ReadBool(root, "hardwareAcceleration", vm.HardwareAcceleration);

            vm.TgAutoStart = ReadBool(root, "tgAutoStart", vm.TgAutoStart);
            vm.TgCfProxyFallback = ReadBool(root, "tgCfProxyFallback", vm.TgCfProxyFallback);
            vm.TgPort = Math.Clamp(ReadInt(root, "tgPort", vm.TgPort), 1, 65535);
            vm.TgHost = ReadNonEmptyString(root, "tgHost", vm.TgHost);
            vm.TgDcIps = ReadString(root, "tgDcIps", vm.TgDcIps);
            vm.TgPoolSize = Math.Clamp(ReadInt(root, "tgPoolSize", vm.TgPoolSize), 0, 32);
            vm.TgBufferKb = Math.Clamp(ReadInt(root, "tgBufferKb", vm.TgBufferKb), 4, 4096);
            vm.TgCfDomains = ReadString(root, "tgCfDomains", vm.TgCfDomains);
            vm.TgWorkerDomains = ReadString(root, "tgWorkerDomains", vm.TgWorkerDomains);
            vm.TgFakeTlsDomain = ReadString(root, "tgFakeTlsDomain", vm.TgFakeTlsDomain);
            vm.TgForceTestDc = ReadBool(root, "tgForceTestDc", vm.TgForceTestDc);
            vm.TgProxyProtocol = ReadBool(root, "tgProxyProtocol", vm.TgProxyProtocol);
            vm.TgNoSecure = ReadBool(root, "tgNoSecure", vm.TgNoSecure);
            vm.TgNoDirect = ReadBool(root, "tgNoDirect", vm.TgNoDirect);

            vm.InstalledFlowsealVersion = ReadNonEmptyString(root, "installedFlowsealVersion", vm.InstalledFlowsealVersion);
            vm.InstalledTgProxyVersion = ReadNonEmptyString(root, "installedTgProxyVersion", vm.InstalledTgProxyVersion);

            vm.LastZapretActiveIntent = ReadBool(root, "lastZapretActive", vm.LastZapretActiveIntent);
            vm.AutoSelectStatusText = ReadString(root, "lastAutoSelectSummary", vm.AutoSelectStatusText);
            vm.WinDivertNetworkOptimization = ReadBool(root, "winDivertNetworkOptimization", vm.WinDivertNetworkOptimization);
            vm.LastAppliedDnsAdapter = ReadString(root, "lastAppliedDnsAdapter", vm.LastAppliedDnsAdapter);
            if (!string.IsNullOrWhiteSpace(vm.LastAppliedDnsAdapter) && string.IsNullOrEmpty(vm.CurrentDnsSubtitle))
            {
                vm.CurrentDnsSubtitle = vm.LastAppliedDnsAdapter;
            }
            string savedDnsName = ReadString(root, "lastAppliedDnsName", string.Empty);
            if (!string.IsNullOrWhiteSpace(savedDnsName))
            {
                vm.CurrentDnsName = savedDnsName;
            }
            vm.LastDnsAppliedUtc = ReadString(root, "lastDnsAppliedUtc", vm.LastDnsAppliedUtc);
            vm.LastListsSavedUtc = ReadString(root, "lastListsSavedUtc", vm.LastListsSavedUtc);
            vm.LastHostsSavedUtc = ReadString(root, "lastHostsSavedUtc", vm.LastHostsSavedUtc);
            vm.LastHostsSnapshot = ReadString(root, "lastHostsSnapshot", vm.LastHostsSnapshot);
            vm.LastDiagnosticsCheckUtc = ReadString(root, "lastDiagnosticsUtc", vm.LastDiagnosticsCheckUtc);
            vm.DnsPurityStatus = ReadNonEmptyString(root, "lastDnsPurityStatus", vm.DnsPurityStatus);
            vm.PacketLossStatus = ReadNonEmptyString(root, "lastPacketLossStatus", vm.PacketLossStatus);

            if (root.TryGetProperty("customSites", out JsonElement sitesEl) && sitesEl.ValueKind == JsonValueKind.Array)
            {
                var sites = new List<string>();
                foreach (JsonElement item in sitesEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? s = item.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(s)) sites.Add(s);
                    }
                }
                vm.SetLoadedCustomSites(sites);
            }

            if (root.TryGetProperty("diagnosticsCache", out JsonElement diagEl) && diagEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in diagEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string id = ReadString(item, "id", string.Empty);
                    string domain = ReadString(item, "domain", string.Empty);
                    DiagnosticServiceItem? target = vm.DiagnosticServices.FirstOrDefault(s =>
                        (!string.IsNullOrEmpty(id) && string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(domain) && string.Equals(s.Domain, domain, StringComparison.OrdinalIgnoreCase)));
                    if (target == null) continue;

                    target.StatusText = ReadNonEmptyString(item, "statusText", target.StatusText);
                    target.LatencyText = ReadNonEmptyString(item, "latencyText", target.LatencyText);
                    target.LatencyMs = ReadInt(item, "latencyMs", target.LatencyMs);
                    target.IsReachable = ReadBool(item, "isReachable", target.IsReachable);
                }
            }

            if (root.TryGetProperty("dnsPingsCache", out JsonElement dnsCacheEl) && dnsCacheEl.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in dnsCacheEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    DnsPresetItem? preset = vm.DnsPresets.FirstOrDefault(p =>
                        string.Equals(p.Id, prop.Name, StringComparison.OrdinalIgnoreCase));
                    if (preset == null) continue;
                    preset.PingText = ReadNonEmptyString(prop.Value, "pingText", preset.PingText);
                    preset.PingMs = ReadInt(prop.Value, "pingMs", preset.PingMs);
                }
            }

            if (root.TryGetProperty("listsSnapshot", out JsonElement listsEl) && listsEl.ValueKind == JsonValueKind.Object)
            {
                vm.ApplyRestoredListBufferIfMissing(0, ReadString(listsEl, "general", string.Empty));
                vm.ApplyRestoredListBufferIfMissing(1, ReadString(listsEl, "exclude", string.Empty));
                vm.ApplyRestoredListBufferIfMissing(2, ReadString(listsEl, "ipsetExclude", string.Empty));
            }

            if (root.TryGetProperty("recentActions", out JsonElement actionsEl) && actionsEl.ValueKind == JsonValueKind.Array)
            {
                var actions = new List<string>();
                foreach (JsonElement item in actionsEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        actions.Add(item.GetString()!);
                    }
                }
                vm.SetLoadedRecentActions(actions);
            }
        }
        catch
        {
            // Keep safe defaults if settings file is absent or malformed
        }
    }

    public static void Save(MainViewModel vm)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectoryPath);

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();

                writer.WriteNumber("themeIndex", vm.ThemeIndex);
                writer.WriteNumber("languageIndex", vm.LanguageIndex);
                writer.WriteString("currentStrategy", vm.CurrentStrategy);
                writer.WriteNumber("gameFilterIndex", vm.GameFilterIndex);
                writer.WriteNumber("ipSetFilterIndex", vm.IpSetFilterIndex);

                string activeDnsId = vm.DnsPresets.FirstOrDefault(p => p.IsActive)?.Id ?? string.Empty;
                writer.WriteString("currentDnsPresetId", activeDnsId);

                writer.WriteBoolean("autostartWinws", vm.AutostartWinws);
                writer.WriteBoolean("autostartApp", vm.AutostartApp);
                writer.WriteBoolean("startMinimized", vm.StartMinimized);
                writer.WriteBoolean("minimizeToTrayOnClose", vm.MinimizeToTrayOnClose);
                writer.WriteBoolean("autostartProxy", vm.AutostartProxy);

                writer.WriteBoolean("traySubmenuStrategies", vm.TraySubmenuStrategies);
                writer.WriteBoolean("traySubmenuGameFilter", vm.TraySubmenuGameFilter);
                writer.WriteBoolean("traySubmenuIpsetFilter", vm.TraySubmenuIpsetFilter);
                writer.WriteBoolean("traySubmenuOpen", vm.TraySubmenuOpen);
                writer.WriteBoolean("trayTools", vm.TrayTools);
                writer.WriteBoolean("trayQuickSettings", vm.TrayQuickSettings);

                writer.WriteBoolean("flushDnsOnStart", vm.FlushDnsOnStart);
                writer.WriteBoolean("disableQuic", vm.DisableQuic);
                writer.WriteBoolean("autoSelectFullMode", vm.AutoSelectFullMode);
                writer.WriteBoolean("enableLogging", vm.EnableLogging);
                writer.WriteBoolean("autoCheckUpdates", vm.AutoCheckUpdates);
                writer.WriteBoolean("autoInstallUpdates", vm.AutoInstallUpdates);
                writer.WriteBoolean("hardwareAcceleration", vm.HardwareAcceleration);

                writer.WriteBoolean("tgAutoStart", vm.TgAutoStart);
                writer.WriteBoolean("tgCfProxyFallback", vm.TgCfProxyFallback);
                writer.WriteNumber("tgPort", vm.TgPort);
                writer.WriteString("tgHost", vm.TgHost);
                writer.WriteString("tgDcIps", vm.TgDcIps);
                writer.WriteNumber("tgPoolSize", vm.TgPoolSize);
                writer.WriteNumber("tgBufferKb", vm.TgBufferKb);
                writer.WriteString("tgCfDomains", vm.TgCfDomains);
                writer.WriteString("tgWorkerDomains", vm.TgWorkerDomains);
                writer.WriteString("tgFakeTlsDomain", vm.TgFakeTlsDomain);
                writer.WriteBoolean("tgForceTestDc", vm.TgForceTestDc);
                writer.WriteBoolean("tgProxyProtocol", vm.TgProxyProtocol);
                writer.WriteBoolean("tgNoSecure", vm.TgNoSecure);
                writer.WriteBoolean("tgNoDirect", vm.TgNoDirect);

                writer.WriteString("installedFlowsealVersion", vm.InstalledFlowsealVersion);
                writer.WriteString("installedTgProxyVersion", vm.InstalledTgProxyVersion);

                writer.WriteBoolean("lastZapretActive", vm.LastZapretActiveIntent);
                writer.WriteString("lastAutoSelectSummary", vm.AutoSelectStatusText);
                writer.WriteBoolean("winDivertNetworkOptimization", vm.WinDivertNetworkOptimization);
                writer.WriteString("lastAppliedDnsName", vm.CurrentDnsName);
                writer.WriteString("lastAppliedDnsAdapter", vm.LastAppliedDnsAdapter);
                writer.WriteString("lastDnsAppliedUtc", vm.LastDnsAppliedUtc);
                writer.WriteString("lastListsSavedUtc", vm.LastListsSavedUtc);
                writer.WriteString("lastHostsSavedUtc", vm.LastHostsSavedUtc);
                writer.WriteString("lastHostsSnapshot", string.IsNullOrEmpty(vm.LastHostsSnapshot) ? vm.HostsText : vm.LastHostsSnapshot);
                writer.WriteString("lastDiagnosticsUtc", vm.LastDiagnosticsCheckUtc);
                writer.WriteString("lastDnsPurityStatus", vm.DnsPurityStatus);
                writer.WriteString("lastPacketLossStatus", vm.PacketLossStatus);

                writer.WritePropertyName("customSites");
                writer.WriteStartArray();
                foreach (string site in vm.GetCustomSitesSnapshot())
                {
                    writer.WriteStringValue(site);
                }
                writer.WriteEndArray();

                writer.WritePropertyName("diagnosticsCache");
                writer.WriteStartArray();
                foreach (DiagnosticServiceItem diag in vm.DiagnosticServices)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", diag.Id);
                    writer.WriteString("domain", diag.Domain);
                    writer.WriteString("statusText", diag.StatusText);
                    writer.WriteString("latencyText", diag.LatencyText);
                    writer.WriteNumber("latencyMs", diag.LatencyMs);
                    writer.WriteBoolean("isReachable", diag.IsReachable);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();

                writer.WritePropertyName("dnsPingsCache");
                writer.WriteStartObject();
                foreach (DnsPresetItem dns in vm.DnsPresets)
                {
                    writer.WritePropertyName(dns.Id);
                    writer.WriteStartObject();
                    writer.WriteString("pingText", dns.PingText);
                    writer.WriteNumber("pingMs", dns.PingMs);
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();

                writer.WritePropertyName("listsSnapshot");
                writer.WriteStartObject();
                writer.WriteString("general", vm.GetListBufferSnapshot(0));
                writer.WriteString("exclude", vm.GetListBufferSnapshot(1));
                writer.WriteString("ipsetExclude", vm.GetListBufferSnapshot(2));
                writer.WriteEndObject();

                writer.WritePropertyName("recentActions");
                writer.WriteStartArray();
                foreach (string action in vm.GetRecentActionsSnapshot())
                {
                    writer.WriteStringValue(action);
                }
                writer.WriteEndArray();

                writer.WriteEndObject();
            }

            byte[] payload = stream.ToArray();
            string tempPath = SettingsFilePath + ".tmp";
            lock (SyncLock)
            {
                File.WriteAllBytes(tempPath, payload);
                File.Move(tempPath, SettingsFilePath, overwrite: true);
            }
        }
        catch
        {
            // Never crash UI on IO failure
        }
    }

    private static void ApplySavedDnsPreset(MainViewModel vm, string dnsPresetId)
    {
        if (string.IsNullOrWhiteSpace(dnsPresetId))
        {
            foreach (DnsPresetItem item in vm.DnsPresets)
            {
                item.IsActive = false;
            }
            vm.CurrentDnsName = "По умолчанию";
            vm.CurrentDnsSubtitle = string.Empty;
            return;
        }

        DnsPresetItem? match = vm.DnsPresets.FirstOrDefault(
            p => string.Equals(p.Id, dnsPresetId, StringComparison.OrdinalIgnoreCase));
        if (match == null)
        {
            return;
        }

        foreach (DnsPresetItem item in vm.DnsPresets)
        {
            item.IsActive = ReferenceEquals(item, match);
        }

        vm.CurrentDnsName = match.Name;
        vm.CurrentDnsSubtitle = string.Empty;
    }

    private static int ReadInt(JsonElement root, string name, int fallback)
    {
        if (root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int val))
        {
            return val;
        }
        return fallback;
    }

    private static bool ReadBool(JsonElement root, string name, bool fallback)
    {
        if (root.TryGetProperty(name, out JsonElement el) &&
            (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
        {
            return el.GetBoolean();
        }
        return fallback;
    }

    private static string ReadString(JsonElement root, string name, string fallback)
    {
        if (root.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString() ?? fallback;
        }
        return fallback;
    }

    private static string ReadNonEmptyString(JsonElement root, string name, string fallback)
    {
        string value = ReadString(root, name, fallback);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
