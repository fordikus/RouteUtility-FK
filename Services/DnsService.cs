using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZapretFK.Services;

public readonly record struct DnsStatusInfo(
    string AdapterName,
    bool IsDhcp,
    string[] Servers,
    string PresetId,
    string DisplayName);

/// <summary>
/// Real Windows IPv4 DNS reader/writer (via NetworkInterface + netsh),
/// DNS cache flusher, and low-latency multi-protocol DNS ping measurer (TCP:53 / DoT:853 / UDP:53).
/// </summary>
public static class DnsService
{
    private static readonly (string Id, string Name, string Primary, string Secondary)[] KnownPresets =
    [
        ("cloudflare", "Cloudflare", "1.1.1.1", "1.0.0.1"),
        ("google", "Google", "8.8.8.8", "8.8.4.4"),
        ("yandex", "Яндекс", "77.88.8.8", "77.88.8.1"),
        ("quad9", "Quad9", "9.9.9.9", "149.112.112.112"),
        ("adguard", "AdGuard", "94.140.14.14", "94.140.15.15"),
        ("comss", "comss.one", "92.223.65.56", "92.223.65.57")
    ];

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern uint DnsFlushResolverCacheNative();

    public static async Task<DnsStatusInfo> GetActiveDnsInfoAsync()
    {
        string adapterName = DetectPrimaryAdapterName();
        string[] servers = ReadAdapterIpv4DnsServers(adapterName);

        bool isDhcp = false;
        if (!string.IsNullOrEmpty(adapterName))
        {
            if (TryReadAdapterDhcpFromRegistryOrNic(adapterName, out bool regDhcp))
            {
                isDhcp = regDhcp;
            }
            else
            {
                string safeAdapter = SanitizeAdapterName(adapterName);
                CommandResult netshRes = await ProcessRunner.RunHiddenAsync(
                    "netsh.exe",
                    $"interface ipv4 show dnsservers name=\"{safeAdapter}\"",
                    2500).ConfigureAwait(false);
                isDhcp = netshRes.StdOut.Contains("DHCP", StringComparison.OrdinalIgnoreCase);
            }
        }

        bool isRouterOrLocalDns = servers.Length == 0 || servers.Any(static s =>
            s.StartsWith("192.168.", StringComparison.Ordinal) ||
            s.StartsWith("10.", StringComparison.Ordinal) ||
            s.StartsWith("172.16.", StringComparison.Ordinal) ||
            s.StartsWith("127.", StringComparison.Ordinal));

        if (isDhcp || isRouterOrLocalDns)
        {
            return new DnsStatusInfo(adapterName, true, servers, "dhcp", "По умолчанию");
        }

        string primary = servers[0];
        foreach (var preset in KnownPresets)
        {
            if (servers.Contains(preset.Primary, StringComparer.OrdinalIgnoreCase) ||
                servers.Contains(preset.Secondary, StringComparer.OrdinalIgnoreCase))
            {
                return new DnsStatusInfo(adapterName, false, servers, preset.Id, preset.Name);
            }
        }

        return new DnsStatusInfo(adapterName, false, servers, "custom", primary);
    }

    public static async Task<(bool Success, string AdapterName, string? Error)> ApplyDnsAsync(
        string primary,
        string? secondary,
        string? adapterName = null)
    {
        if (!IPAddress.TryParse(primary?.Trim(), out _))
        {
            return (false, string.Empty, "Некорректный основной DNS-адрес.");
        }

        bool hasSecondary = !string.IsNullOrWhiteSpace(secondary) && IPAddress.TryParse(secondary.Trim(), out _);
        string targetAdapter = SanitizeAdapterName(string.IsNullOrWhiteSpace(adapterName) ? DetectPrimaryAdapterName() : adapterName);

        string setCmd = $"interface ipv4 set dnsservers name=\"{targetAdapter}\" source=static address={primary.Trim()} register=primary validate=no";
        string? addCmd = hasSecondary
            ? $"interface ipv4 add dnsservers name=\"{targetAdapter}\" address={secondary!.Trim()} index=2 validate=no"
            : null;

        if (ProcessRunner.IsAdministrator())
        {
            bool batchOk = addCmd != null
                ? await RunNetshBatchAsync(new[] { setCmd, addCmd }).ConfigureAwait(false)
                : (await ProcessRunner.RunHiddenAsync("netsh.exe", setCmd, 4000).ConfigureAwait(false)).Ok;

            if (batchOk)
            {
                await FlushDnsAsync().ConfigureAwait(false);
                return (true, targetAdapter, null);
            }
        }

        CommandResult res = await ProcessRunner.RunHiddenAsync("netsh.exe", setCmd, 4000).ConfigureAwait(false);
        if (!res.Ok)
        {
            string fullCmd = addCmd != null
                ? $"/c netsh {setCmd} && netsh {addCmd} && ipconfig /flushdns"
                : $"/c netsh {setCmd} && ipconfig /flushdns";
            bool elevatedOk = await ProcessRunner.RunElevatedAsync("cmd.exe", fullCmd).ConfigureAwait(false);
            return elevatedOk
                ? (true, targetAdapter, null)
                : (false, targetAdapter, string.IsNullOrEmpty(res.StdErr) ? res.StdOut : res.StdErr);
        }

        if (addCmd != null)
        {
            await ProcessRunner.RunHiddenAsync("netsh.exe", addCmd, 4000).ConfigureAwait(false);
        }

        await FlushDnsAsync().ConfigureAwait(false);
        return (true, targetAdapter, null);
    }

    private static async Task<bool> RunNetshBatchAsync(string[] commands)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo("netsh.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            if (!proc.Start())
            {
                return false;
            }

            foreach (string cmd in commands)
            {
                await proc.StandardInput.WriteLineAsync(cmd).ConfigureAwait(false);
            }
            await proc.StandardInput.WriteLineAsync("bye").ConfigureAwait(false);
            proc.StandardInput.Close();

            using var cts = new CancellationTokenSource(4000);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadAdapterDhcpFromRegistryOrNic(string adapterName, out bool isDhcp)
    {
        isDhcp = false;
        try
        {
            NetworkInterface? nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Name, adapterName, StringComparison.OrdinalIgnoreCase));
            if (nic == null)
            {
                return false;
            }

            string guid = nic.Id;
            if (!string.IsNullOrWhiteSpace(guid))
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                    $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{guid}");
                if (key != null)
                {
                    string staticNs = (key.GetValue("NameServer")?.ToString() ?? string.Empty).Trim();
                    isDhcp = string.IsNullOrEmpty(staticNs);
                    return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }

    public static async Task<(bool Success, string AdapterName, string? Error)> ResetToDhcpAsync(string? adapterName = null)
    {
        string targetAdapter = SanitizeAdapterName(string.IsNullOrWhiteSpace(adapterName) ? DetectPrimaryAdapterName() : adapterName);
        string dhcpCmd = $"interface ipv4 set dnsservers name=\"{targetAdapter}\" source=dhcp";
        CommandResult res = await ProcessRunner.RunHiddenAsync("netsh.exe", dhcpCmd, 4000).ConfigureAwait(false);

        if (!res.Ok)
        {
            bool elevatedOk = await ProcessRunner.RunElevatedAsync("cmd.exe", $"/c netsh {dhcpCmd} && ipconfig /flushdns").ConfigureAwait(false);
            return elevatedOk
                ? (true, targetAdapter, null)
                : (false, targetAdapter, string.IsNullOrEmpty(res.StdErr) ? res.StdOut : res.StdErr);
        }

        await FlushDnsAsync().ConfigureAwait(false);
        return (true, targetAdapter, null);
    }

    public static async Task<bool> FlushDnsAsync()
    {
        try
        {
            if (DnsFlushResolverCacheNative() != 0)
            {
                return true;
            }
        }
        catch
        {
        }

        CommandResult res = await ProcessRunner.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500).ConfigureAwait(false);
        return res.Ok;
    }

    public static async Task<int?> MeasureDnsPingAsync(string ip, CancellationToken ct = default)
    {
        (_, int pingMs) = await MeasureDnsPingWithMsAsync(ip, ct).ConfigureAwait(false);
        return pingMs > 0 ? pingMs : null;
    }

    public static async Task<(string Text, int PingMs)> MeasureDnsPingWithMsAsync(string ip, CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(ip, out IPAddress? addr))
        {
            return ("Таймаут", -1);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(1200);

        // Primary low-overhead TCP:53 handshake first (avoids 18+ concurrent UDP/TLS storms that inflate RTT)
        int? tcpMs = await ProbeTcpDnsAsync(addr, 53, cts.Token).ConfigureAwait(false);
        if (tcpMs.HasValue)
        {
            return ($"{tcpMs.Value} ms", tcpMs.Value);
        }

        // Fallback to UDP:53 (or DoT for comss if ISP filters port 53)
        int? udpMs = await ProbeUdpDnsQueryAsync(addr, cts.Token).ConfigureAwait(false);
        if (udpMs.HasValue)
        {
            return ($"{udpMs.Value} ms", udpMs.Value);
        }

        if (ip.StartsWith("92.223.", StringComparison.Ordinal))
        {
            int? dotMs = await ProbeDotAsync(addr, "dns.comss.one", cts.Token).ConfigureAwait(false);
            if (dotMs.HasValue)
            {
                return ($"{dotMs.Value} ms", dotMs.Value);
            }
        }

        return ("Таймаут", -1);
    }

    private static readonly System.Text.RegularExpressions.Regex VirtualNicSkipRegex = new(
        @"hyper-v|vethernet|vmware|virtualbox|vbox|loopback|teredo|isatap|wan miniport|bluetooth|npcap|radmin|zerotier|tap|tun|wintun|wireguard|amnezia",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string DetectPrimaryAdapterName()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(static n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .ToList();

            var physical = candidates
                .Where(n => !VirtualNicSkipRegex.IsMatch($"{n.Name} {n.Description}"))
                .ToList();

            var ordered = physical.Count > 0 ? physical.Concat(candidates.Except(physical)) : candidates;

            // Prefer physical adapter that actually owns an IPv4 default gateway
            foreach (NetworkInterface nic in ordered)
            {
                try
                {
                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                                        !IPAddress.Any.Equals(g.Address)))
                    {
                        return nic.Name;
                    }
                }
                catch
                {
                }
            }

            if (candidates.Count > 0)
            {
                return candidates[0].Name;
            }
        }
        catch
        {
        }

        return "Ethernet";
    }

    private static string[] ReadAdapterIpv4DnsServers(string adapterName)
    {
        try
        {
            NetworkInterface? nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Name, adapterName, StringComparison.OrdinalIgnoreCase));
            if (nic == null)
            {
                return Array.Empty<string>();
            }

            return nic.GetIPProperties().DnsAddresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static string SanitizeAdapterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Ethernet";
        }
        return System.Text.RegularExpressions.Regex.Replace(name, "[\"`$&|<>^;]", "").Trim();
    }

    private static async Task<int?> ProbeTcpDnsAsync(IPAddress addr, int port, CancellationToken ct)
    {
        try
        {
            using var sock = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            var sw = Stopwatch.StartNew();
            await sock.ConnectAsync(addr, port, ct).ConfigureAwait(false);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<int?> ProbeDotAsync(IPAddress addr, string sniHost, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient(addr.AddressFamily);
            var sw = Stopwatch.StartNew();
            await client.ConnectAsync(addr, 853, ct).ConfigureAwait(false);
            using var ssl = new SslStream(client.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = sniHost,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, ct).ConfigureAwait(false);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<int?> ProbeUdpDnsQueryAsync(IPAddress addr, CancellationToken ct)
    {
        try
        {
            byte[] dnsQuery =
            [
                0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x06, (byte)'g', (byte)'o', (byte)'o', (byte)'g', (byte)'l', (byte)'e',
                0x03, (byte)'c', (byte)'o', (byte)'m', 0x00,
                0x00, 0x01, 0x00, 0x01
            ];

            using var udp = new UdpClient(addr.AddressFamily);
            var endpoint = new IPEndPoint(addr, 53);
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(dnsQuery, endpoint, ct).ConfigureAwait(false);
            _ = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
    }
}
