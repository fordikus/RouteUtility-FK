using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

public readonly record struct UpdateCheckOutcome(
    bool Success,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string StatusText,
    string? ReleaseUrl);

/// <summary>
/// Real GitHub release/content updater for Flowseal 1.x/2.x strategies/lua/lists,
/// winws/winws2/WinDivert core (bol-van), TgWsProxy metadata, and Zapret FK releases.
/// </summary>
public static class UpdatesService
{
    public const string CurrentAppVersion = "v1.5.1";
    public const string AppRepo = "fordikus/RouteUtility-FK";
    private const string DefaultFlowsealVersion = "v2.0.0";
    private const string DefaultCoreVersion = "v72.13";
    private const string DefaultCore2Version = "v1.0.8";
    private const string DefaultTgProxyVersion = "v1.12.0";
    private const string FlowsealRepo = "Flowseal/zapret-discord-youtube";
    private const string CoreRepo = "bol-van/zapret";
    private const string Core2Repo = "bol-van/zapret2";

    private static readonly string[] FlowsealBatFiles =
    [
        "general.bat",
        "general (ALT).bat", "general (ALT2).bat", "general (ALT3).bat", "general (ALT4).bat",
        "general (ALT5).bat", "general (ALT6).bat", "general (ALT7).bat", "general (ALT8).bat",
        "general (ALT9).bat", "general (ALT10).bat", "general (ALT11).bat", "general (ALT12).bat",
        "general (ALT13).bat", "general (ALT14).bat", "general (EXP).bat",
        "general (FAKE TLS AUTO).bat", "general (FAKE TLS AUTO ALT).bat",
        "general (FAKE TLS AUTO ALT2).bat", "general (FAKE TLS AUTO ALT3).bat",
        "general (FAKE TLS AUTO ALT4).bat",
        "general (SIMPLE FAKE).bat", "general (SIMPLE FAKE ALT).bat", "general (SIMPLE FAKE ALT2).bat"
    ];

    private static readonly HttpClient GitHubClient = CreateClient(useProxy: true);
    private static readonly HttpClient DirectGitHubClient = CreateClient(useProxy: false);

    private static HttpClient CreateClient(bool useProxy)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ZapretFK/1.5.1");
        return client;
    }

    public static string ReadLocalCoreVersion(bool useV2Engine = false)
    {
        try
        {
            string fileName = useV2Engine ? "engine2-version.txt" : "engine-version.txt";
            string verFile = Path.Combine(AppPaths.BinDir, fileName);
            if (File.Exists(verFile))
            {
                string raw = File.ReadAllText(verFile, Encoding.UTF8).Trim();
                if (!string.IsNullOrEmpty(raw))
                {
                    return raw.StartsWith('v') || raw.StartsWith('V') ? "v" + raw[1..] : "v" + raw;
                }
            }
        }
        catch
        {
        }
        return useV2Engine ? DefaultCore2Version : DefaultCoreVersion;
    }

    public static async Task<UpdateCheckOutcome> CheckFlowsealAsync(string? installedVersion, CancellationToken ct = default)
    {
        const string repo = "Flowseal/zapret-discord-youtube";
        string current = string.IsNullOrWhiteSpace(installedVersion) ? DefaultFlowsealVersion : installedVersion;
        var res = await FetchLatestReleaseTagAsync(repo, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? $"Не удалось проверить {repo} (HTTP {res.HttpStatus})"
                : $"Не удалось проверить {repo} (проверьте сеть)";
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.CheckedUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, current);
        string text = newer
            ? $"Доступно обновление {res.Tag} (текущая {current})"
            : $"Установлена последняя версия ({res.Tag})";
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.CheckedUrl);
    }

    public static async Task<(bool Success, string? NewVersion, string Message)> UpdateFlowsealAsync(
        WinwsService winws,
        Action<string, LogLevel> log,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"zfk_flowseal_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        try
        {
            AppPaths.EnsureRuntimeEnvironment(log);

            var strategies = new Dictionary<string, string>(StringComparer.Ordinal);
            string? sourceRoot = null;

            byte[] zipBytes = await DownloadBytesFollowingRedirectsAsync(
                $"https://github.com/{FlowsealRepo}/archive/refs/heads/main.zip", ct).ConfigureAwait(false);

            if (zipBytes.Length >= 4096)
            {
                Directory.CreateDirectory(tempDir);
                string zipPath = Path.Combine(tempDir, "flowseal.zip");
                await File.WriteAllBytesAsync(zipPath, zipBytes, ct).ConfigureAwait(false);

                string extractDir = Path.Combine(tempDir, "ext");
                ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
                string[] subDirs = Directory.GetDirectories(extractDir);
                string[] topFiles = Directory.GetFiles(extractDir);
                sourceRoot = topFiles.Length == 0 && subDirs.Length == 1 ? subDirs[0] : extractDir;

                foreach (string batPath in Directory.GetFiles(sourceRoot, "general*.bat", SearchOption.TopDirectoryOnly))
                {
                    string body = await File.ReadAllTextAsync(batPath, ct).ConfigureAwait(false);
                    string? parsedArgs = ExtractWinwsArgsFromBat(body);
                    if (!string.IsNullOrWhiteSpace(parsedArgs))
                    {
                        strategies[WinwsService.NormalizeStrategyName(Path.GetFileNameWithoutExtension(batPath))] = parsedArgs;
                    }
                }
            }

            if (strategies.Count == 0)
            {
                foreach (string batName in FlowsealBatFiles)
                {
                    string url = $"https://raw.githubusercontent.com/{FlowsealRepo}/main/{Uri.EscapeDataString(batName)}";
                    try
                    {
                        using HttpResponseMessage res = await GitHubClient.GetAsync(url, ct).ConfigureAwait(false);
                        if (!res.IsSuccessStatusCode) continue;

                        string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        string? parsedArgs = ExtractWinwsArgsFromBat(body);
                        if (!string.IsNullOrWhiteSpace(parsedArgs))
                        {
                            strategies[WinwsService.NormalizeStrategyName(Path.GetFileNameWithoutExtension(batName))] = parsedArgs;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (strategies.Count > 0)
            {
                using var ms = new MemoryStream();
                using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    foreach ((string key, string val) in strategies)
                    {
                        writer.WriteString(key, val);
                    }
                    writer.WriteEndObject();
                }

                string dst = Path.Combine(AppPaths.WritableDataDir, "flowseal-strategies.json");
                Directory.CreateDirectory(AppPaths.WritableDataDir);
                File.WriteAllBytes(dst, ms.ToArray());
                winws.InvalidateStrategiesCache();
            }

            // Sync lua/ scripts for Flowseal 2.x (winws2.exe)
            if (!string.IsNullOrEmpty(sourceRoot))
            {
                string srcLua = Path.Combine(sourceRoot, "lua");
                if (Directory.Exists(srcLua))
                {
                    Directory.CreateDirectory(AppPaths.LuaDir);
                    foreach (string luaFile in Directory.GetFiles(srcLua, "*.lua", SearchOption.TopDirectoryOnly))
                    {
                        File.Copy(luaFile, Path.Combine(AppPaths.LuaDir, Path.GetFileName(luaFile)), overwrite: true);
                    }
                }

                string srcBin = Path.Combine(sourceRoot, "bin");
                if (Directory.Exists(srcBin))
                {
                    Directory.CreateDirectory(AppPaths.BinDir);
                    var pending = new List<(string Src, string Dst, bool LocksDriver)>();
                    foreach (string f in Directory.GetFiles(srcBin, "*", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileName(f);
                        string dst = Path.Combine(AppPaths.BinDir, name);
                        byte[] srcBytes = await File.ReadAllBytesAsync(f, ct).ConfigureAwait(false);
                        if (File.Exists(dst))
                        {
                            try
                            {
                                byte[] dstBytes = await File.ReadAllBytesAsync(dst, ct).ConfigureAwait(false);
                                if (dstBytes.AsSpan().SequenceEqual(srcBytes)) continue;
                            }
                            catch { }
                        }
                        bool locks = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                                     name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                                     name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
                        pending.Add((f, dst, locks));
                    }

                    if (pending.Count > 0)
                    {
                        if (pending.Any(p => p.LocksDriver))
                        {
                            await winws.StopServiceAsync(silent: true, log).ConfigureAwait(false);
                            await Task.Delay(250, ct).ConfigureAwait(false);
                        }

                        foreach ((string srcF, string dstF, _) in pending)
                        {
                            try { File.Copy(srcF, dstF, overwrite: true); } catch { }
                        }
                    }
                }
            }

            // Fallback bin sync if archive wasn't used
            try
            {
                using HttpResponseMessage binResp = await GitHubClient
                    .GetAsync($"https://api.github.com/repos/{FlowsealRepo}/contents/bin", ct)
                    .ConfigureAwait(false);
                if (binResp.IsSuccessStatusCode)
                {
                    byte[] rawJson = await binResp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    using JsonDocument doc = JsonDocument.Parse(rawJson);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in doc.RootElement.EnumerateArray())
                        {
                            string? name = item.TryGetProperty("name", out var np) ? np.GetString() : null;
                            string? dl = item.TryGetProperty("download_url", out var dp) ? dp.GetString() : null;
                            long expectedSize = item.TryGetProperty("size", out var sp) && sp.TryGetInt64(out long s) ? s : -1;

                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;

                            string targetPath = Path.Combine(AppPaths.BinDir, Path.GetFileName(name));
                            bool needsDownload = !File.Exists(targetPath) ||
                                                 (expectedSize > 0 && new FileInfo(targetPath).Length != expectedSize);
                            if (!needsDownload) continue;

                            try
                            {
                                byte[] fileBytes = await DownloadBytesFollowingRedirectsAsync(dl, ct).ConfigureAwait(false);
                                if (fileBytes.Length > 0) File.WriteAllBytes(targetPath, fileBytes);
                            }
                            catch { }
                        }
                    }
                }
            }
            catch
            {
            }

            // Sync updated domain lists additively (preserving FK + custom entries)
            int listsAdded = 0;
            foreach (string listName in new[] { "list-general.txt", "list-google.txt", "list-exclude.txt", "ipset-exclude.txt" })
            {
                string listUrl = $"https://raw.githubusercontent.com/{FlowsealRepo}/main/lists/{listName}";
                try
                {
                    byte[] bytes = await DownloadBytesFollowingRedirectsAsync(listUrl, ct).ConfigureAwait(false);
                    if (bytes.Length > 0)
                    {
                        string content = Encoding.UTF8.GetString(bytes);
                        listsAdded += AppPaths.MergeMissingLinesIntoFile(Path.Combine(AppPaths.ListsDir, listName), content);
                    }
                }
                catch { }
            }

            // Sync ipset-all database (.service/ipset-service.txt) into both backup paths
            try
            {
                byte[] ipsetBytes = await DownloadBytesFollowingRedirectsAsync(
                    $"https://raw.githubusercontent.com/{FlowsealRepo}/refs/heads/main/.service/ipset-service.txt",
                    ct).ConfigureAwait(false);
                if (ipsetBytes.Length > 1024)
                {
                    string backupA = Path.Combine(AppPaths.ListsDir, "ipset-all.txt.backup");
                    string backupB = Path.Combine(AppPaths.ListsDir, "ipset-all.backup.txt");
                    string activeIpset = Path.Combine(AppPaths.ListsDir, "ipset-all.txt");
                    File.WriteAllBytes(backupA, ipsetBytes);
                    File.WriteAllBytes(backupB, ipsetBytes);

                    if (File.Exists(activeIpset))
                    {
                        string cur = File.ReadAllText(activeIpset, Encoding.UTF8).Trim();
                        if (!string.IsNullOrEmpty(cur) && !string.Equals(cur, "203.0.113.113/32", StringComparison.Ordinal))
                        {
                            File.WriteAllBytes(activeIpset, ipsetBytes);
                        }
                    }
                }
            }
            catch { }

            string latestTag = await GetLatestReleaseTagAsync(FlowsealRepo, ct).ConfigureAwait(false)
                               ?? DefaultFlowsealVersion;
            string engineTag = winws.IsCurrentEngineV2() ? "winws2/Lua" : "winws";
            string listsNote = listsAdded > 0 ? $", +{listsAdded} записей в списки" : string.Empty;
            log($"База стратегий Flowseal обновлена ({latestTag}, {engineTag}, {strategies.Count} пресетов{listsNote})", LogLevel.Success);
            return (true, latestTag, $"Обновлено до {latestTag} ({strategies.Count} стратегий)");
        }
        catch (Exception ex)
        {
            log($"Ошибка обновления Flowseal: {ex.Message}", LogLevel.Error);
            return (false, null, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static async Task<UpdateCheckOutcome> CheckCoreAsync(bool useV2Engine = false, CancellationToken ct = default)
    {
        string repo = useV2Engine ? Core2Repo : CoreRepo;
        string current = ReadLocalCoreVersion(useV2Engine);
        var res = await FetchLatestReleaseTagAsync(repo, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? $"Не удалось проверить {repo} (HTTP {res.HttpStatus})"
                : $"Не удалось проверить {repo}";
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.CheckedUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, current);
        string text = newer
            ? $"Доступна версия ядра {res.Tag} (текущая {current})"
            : $"Установлена последняя версия ({res.Tag})";
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.CheckedUrl);
    }

    public static async Task<UpdateCheckOutcome> CheckTgProxyAsync(string? installedVersion, CancellationToken ct = default)
    {
        const string repo = "Flowseal/tg-ws-proxy";
        string current = string.IsNullOrWhiteSpace(installedVersion) ? DefaultTgProxyVersion : installedVersion;
        var res = await FetchLatestReleaseTagAsync(repo, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? $"Не удалось проверить {repo} (HTTP {res.HttpStatus})"
                : $"Не удалось проверить {repo}";
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.CheckedUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, current);
        string text = newer
            ? $"Доступно обновление протокола {res.Tag} (текущая {current})"
            : $"Установлена последняя версия ({res.Tag})";
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.CheckedUrl);
    }

    public static async Task<UpdateCheckOutcome> CheckAppUpdateAsync(CancellationToken ct = default)
    {
        var res = await FetchLatestReleaseTagAsync(AppRepo, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string msg = res.HttpStatus == 404
                ? $"Релизы в {AppRepo} пока не опубликованы"
                : (res.HttpStatus > 0
                    ? $"Ошибка проверки {AppRepo} (HTTP {res.HttpStatus})"
                    : $"Не удалось связаться с {AppRepo}");
            return new UpdateCheckOutcome(false, false, CurrentAppVersion, CurrentAppVersion, msg, res.CheckedUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, CurrentAppVersion);
        string text = newer
            ? $"Доступна новая версия Zapret FK {res.Tag}"
            : $"Установлена последняя версия ({res.Tag})";
        return new UpdateCheckOutcome(true, newer, CurrentAppVersion, res.Tag, text, res.CheckedUrl);
    }

    public static async Task<string?> GetLatestReleaseTagAsync(string repo, CancellationToken ct = default)
    {
        var res = await FetchLatestReleaseTagAsync(repo, ct).ConfigureAwait(false);
        return res.Tag;
    }

    private static async Task<(bool Ok, int HttpStatus, string? Tag, string CheckedUrl)> FetchLatestReleaseTagAsync(string repo, CancellationToken ct)
    {
        var first = await FetchLatestReleaseTagWithClientAsync(GitHubClient, repo, ct).ConfigureAwait(false);
        if (first.Ok || first.HttpStatus == 404)
        {
            return first;
        }

        // Retry bypassing system proxy if system proxy dropped or timed out the connection
        var direct = await FetchLatestReleaseTagWithClientAsync(DirectGitHubClient, repo, ct).ConfigureAwait(false);
        return direct.Ok || direct.HttpStatus > 0 ? direct : first;
    }

    private static async Task<(bool Ok, int HttpStatus, string? Tag, string CheckedUrl)> FetchLatestReleaseTagWithClientAsync(
        HttpClient client,
        string repo,
        CancellationToken ct)
    {
        string releasesUrl = $"https://github.com/{repo}/releases";
        string tagsUrl = $"https://github.com/{repo}/tags";
        int lastStatus = 0;

        // 1. Lightweight redirect check on /releases/latest (no API rate limit)
        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{repo}/releases/latest");
            using HttpResponseMessage headRes = await client.SendAsync(headReq, ct).ConfigureAwait(false);
            lastStatus = (int)headRes.StatusCode;
            if ((int)headRes.StatusCode is >= 300 and < 400 && headRes.Headers.Location != null)
            {
                string loc = headRes.Headers.Location.ToString();
                Match m = Regex.Match(loc, @"/releases/tag/([^/?#]+)");
                if (m.Success)
                {
                    return (true, 200, Uri.UnescapeDataString(m.Groups[1].Value), releasesUrl);
                }
            }
        }
        catch
        {
        }

        // 2. GitHub Atom feeds (/releases.atom, then /tags.atom) — zero API rate limit (never hits 403)
        foreach ((string feedUrl, string targetUrl) in new[]
        {
            ($"https://github.com/{repo}/releases.atom", releasesUrl),
            ($"https://github.com/{repo}/tags.atom", tagsUrl)
        })
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, feedUrl);
                req.Headers.TryAddWithoutValidation("Accept", "application/atom+xml, application/xml, text/xml");
                using HttpResponseMessage feedRes = await client.SendAsync(req, ct).ConfigureAwait(false);
                if (feedRes.IsSuccessStatusCode)
                {
                    string xml = await feedRes.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Match tagLinkMatch = Regex.Match(xml, @"/releases/tag/([^""'<\s?#]+)");
                    if (tagLinkMatch.Success)
                    {
                        return (true, 200, Uri.UnescapeDataString(tagLinkMatch.Groups[1].Value), targetUrl);
                    }
                    Match entryIdMatch = Regex.Match(xml, @"<entry>[\s\S]*?<id>[^<]*/([^/<]+)</id>");
                    if (entryIdMatch.Success)
                    {
                        return (true, 200, Uri.UnescapeDataString(entryIdMatch.Groups[1].Value), targetUrl);
                    }
                    // Valid feed for an existing repo that simply has 0 releases/tags yet
                    if (xml.Contains("<feed", StringComparison.OrdinalIgnoreCase) &&
                        feedUrl.EndsWith("/tags.atom", StringComparison.Ordinal))
                    {
                        return (false, 404, null, releasesUrl);
                    }
                }
                else if ((int)feedRes.StatusCode == 404)
                {
                    lastStatus = 404;
                }
            }
            catch
            {
            }
        }

        // 3. Fallback to GitHub REST API only if web/atom checks couldn't resolve
        try
        {
            using var apiReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
            apiReq.Headers.TryAddWithoutValidation("Accept", "application/vnd.github.v3+json");
            using HttpResponseMessage apiRes = await client.SendAsync(apiReq, ct).ConfigureAwait(false);
            lastStatus = (int)apiRes.StatusCode;
            if (apiRes.IsSuccessStatusCode)
            {
                byte[] bytes = await apiRes.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(bytes);
                if (doc.RootElement.TryGetProperty("tag_name", out JsonElement tagEl))
                {
                    return (true, lastStatus, tagEl.GetString(), releasesUrl);
                }
            }
        }
        catch
        {
        }

        // Fallback to Git tags API if releases endpoint returned 404 (tag-only repos)
        try
        {
            using var tagsReq = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/tags?per_page=1");
            tagsReq.Headers.TryAddWithoutValidation("Accept", "application/vnd.github.v3+json");
            using HttpResponseMessage tagsRes = await client.SendAsync(tagsReq, ct).ConfigureAwait(false);
            if (tagsRes.IsSuccessStatusCode)
            {
                byte[] bytes = await tagsRes.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(bytes);
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                {
                    JsonElement first = doc.RootElement[0];
                    if (first.TryGetProperty("name", out JsonElement nameEl))
                    {
                        return (true, (int)tagsRes.StatusCode, nameEl.GetString(), tagsUrl);
                    }
                }
            }
            else if (lastStatus == 0)
            {
                lastStatus = (int)tagsRes.StatusCode;
            }
        }
        catch
        {
        }

        return (false, lastStatus, null, releasesUrl);
    }

    public static bool IsRemoteNewer(string remote, string local)
    {
        int[] r = ParseVersionParts(remote);
        int[] l = ParseVersionParts(local);
        int len = Math.Max(3, Math.Max(r.Length, l.Length));
        for (int i = 0; i < len; i++)
        {
            int rv = i < r.Length ? r[i] : 0;
            int lv = i < l.Length ? l[i] : 0;
            if (rv > lv) return true;
            if (rv < lv) return false;
        }
        return false;
    }

    private static int[] ParseVersionParts(string version)
    {
        string cleaned = Regex.Replace((version ?? string.Empty).Trim().TrimStart('v', 'V'), @"[^0-9.].*$", "");
        return cleaned.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out int n) ? n : 0)
            .ToArray();
    }

    private static string? ExtractWinwsArgsFromBat(string batContent)
    {
        if (string.IsNullOrWhiteSpace(batContent))
        {
            return null;
        }

        string joined = Regex.Replace(batContent, @"\^\s*\r?\n(?:\s*\r?\n)*\s*", " ");
        foreach (string rawLine in joined.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("::", StringComparison.Ordinal) ||
                line.StartsWith("@echo", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Match m = Regex.Match(line, @"winws2?\.exe""?\s+(.+)$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                return m.Groups[1].Value.Trim();
            }
        }

        return null;
    }

    private static async Task<byte[]> DownloadBytesFollowingRedirectsAsync(string url, CancellationToken ct)
    {
        string currentUrl = url;
        for (int hop = 0; hop < 5; hop++)
        {
            using HttpResponseMessage res = await GitHubClient.GetAsync(currentUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location != null)
            {
                currentUrl = res.Headers.Location.IsAbsoluteUri
                    ? res.Headers.Location.ToString()
                    : new Uri(new Uri(currentUrl), res.Headers.Location).ToString();
                continue;
            }

            if (!res.IsSuccessStatusCode)
            {
                return [];
            }

            return await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        }
        return [];
    }
}
