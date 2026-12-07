using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretFK.Services;

/// <summary>
/// Fetches and caches high-resolution website favicons (Touch Icons, HTML link icons,
/// Google S2 128px, Yandex, DuckDuckGo, and /favicon.ico) onto local disk for Diagnostics cards.
/// </summary>
public static partial class FaviconService
{
    private static readonly string CacheDir = Path.Combine(AppPaths.WritableDataDir, "favicons");
    private static readonly TimeSpan CacheTtl = TimeSpan.FromDays(30);
    private static readonly ConcurrentDictionary<string, Task<string?>> InFlight = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient Client = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 4,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(4)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept",
            "image/png,image/x-icon,image/jpeg,image/*;q=0.5,*/*;q=0.1");
        return client;
    }

    public static string? GetCachedIconUri(string domainOrUrl)
    {
        string? host = ExtractHost(domainOrUrl);
        if (string.IsNullOrEmpty(host))
        {
            return null;
        }

        foreach (string candidateHost in EnumerateCandidateHosts(host))
        {
            string? path = FindValidCachedFile(candidateHost);
            if (!string.IsNullOrEmpty(path))
            {
                return new Uri(path).AbsoluteUri;
            }
        }
        return null;
    }

    public static Task<string?> GetOrFetchIconUriAsync(string domainOrUrl, CancellationToken ct = default)
    {
        string? host = ExtractHost(domainOrUrl);
        if (string.IsNullOrEmpty(host))
        {
            return Task.FromResult<string?>(null);
        }

        string? cached = GetCachedIconUri(host);
        if (!string.IsNullOrEmpty(cached))
        {
            return Task.FromResult<string?>(cached);
        }

        return InFlight.GetOrAdd(host, h => FetchAndCacheAsync(h, ct));
    }

    private static async Task<string?> FetchAndCacheAsync(string host, CancellationToken ct)
    {
        try
        {
            foreach (string targetHost in EnumerateCandidateHosts(host))
            {
                (byte[] Bytes, string Ext)? fetched = await TryFetchBestForHostAsync(targetHost, ct).ConfigureAwait(false);
                if (fetched == null)
                {
                    continue;
                }

                string savedPath = SaveToCache(targetHost, fetched.Value.Bytes, fetched.Value.Ext);
                if (!string.IsNullOrEmpty(savedPath))
                {
                    return new Uri(savedPath).AbsoluteUri;
                }
            }
        }
        catch
        {
        }
        finally
        {
            InFlight.TryRemove(host, out _);
        }
        return null;
    }

    private sealed record FetchedIcon(byte[] Bytes, string Ext, int MaxDim);

    private static async Task<(byte[] Bytes, string Ext)?> TryFetchBestForHostAsync(string host, CancellationToken ct)
    {
        const int PreferredHdDim = 64;
        FetchedIcon? bestPartial = null;

        void TrackCandidate(FetchedIcon? candidate)
        {
            if (candidate == null) return;
            if (bestPartial == null || candidate.MaxDim > bestPartial.MaxDim)
            {
                bestPartial = candidate;
            }
        }

        // Race direct touch icons, HTML head discovery, Google S2 128px, and Yandex 120px in parallel
        // with a bounded ceiling so slow/blocked hosts never stall resolving a crisp HD icon.
        using var hdCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hdCts.CancelAfter(TimeSpan.FromMilliseconds(2400));

        Task<FetchedIcon?> touch1Task = TryDownloadImageAsync($"https://{host}/apple-touch-icon.png", minBytes: 256, minDim: 24, hdCts.Token);
        Task<FetchedIcon?> touch2Task = TryDownloadImageAsync($"https://{host}/apple-touch-icon-precomposed.png", minBytes: 256, minDim: 24, hdCts.Token);
        Task<FetchedIcon?> googleTask = TryDownloadImageAsync(
            $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(host)}&sz=128",
            minBytes: 250,
            minDim: 24,
            hdCts.Token);
        Task<FetchedIcon?> yandexTask = TryDownloadImageAsync(
            $"https://favicon.yandex.net/favicon/v2/https://{Uri.EscapeDataString(host)}?size=120",
            minBytes: 250,
            minDim: 24,
            hdCts.Token);

        Task<FetchedIcon?> htmlTask = TryFetchBestHtmlIconAsync(host, hdCts.Token);

        try
        {
            await Task.WhenAny(
                Task.WhenAll(touch1Task, touch2Task, htmlTask, googleTask, yandexTask),
                Task.Delay(2500, ct)).ConfigureAwait(false);
        }
        catch
        {
        }

        FetchedIcon?[] prioritized =
        [
            touch1Task.IsCompletedSuccessfully ? touch1Task.Result : null,
            touch2Task.IsCompletedSuccessfully ? touch2Task.Result : null,
            htmlTask.IsCompletedSuccessfully ? htmlTask.Result : null,
            googleTask.IsCompletedSuccessfully ? googleTask.Result : null,
            yandexTask.IsCompletedSuccessfully ? yandexTask.Result : null
        ];

        foreach (FetchedIcon? candidate in prioritized)
        {
            if (candidate != null && candidate.MaxDim >= PreferredHdDim)
            {
                return (candidate.Bytes, candidate.Ext);
            }
            TrackCandidate(candidate);
        }

        if (bestPartial != null)
        {
            return (bestPartial.Bytes, bestPartial.Ext);
        }

        // 5. DuckDuckGo Icon Cache
        FetchedIcon? ddgImg = await TryDownloadImageAsync(
            $"https://icons.duckduckgo.com/ip3/{Uri.EscapeDataString(host)}.ico",
            minBytes: 150,
            minDim: 0,
            ct).ConfigureAwait(false);
        if (ddgImg != null)
        {
            return (ddgImg.Bytes, ddgImg.Ext);
        }

        // 6. Fallback to standard /favicon.ico even at 16x16 so sites never remain a generic globe when an icon exists
        FetchedIcon? directIco = await TryDownloadImageAsync($"https://{host}/favicon.ico", minBytes: 80, minDim: 0, ct).ConfigureAwait(false);
        if (directIco != null)
        {
            return (directIco.Bytes, directIco.Ext);
        }

        FetchedIcon? httpIco = await TryDownloadImageAsync($"http://{host}/favicon.ico", minBytes: 80, minDim: 0, ct).ConfigureAwait(false);
        return httpIco != null ? (httpIco.Bytes, httpIco.Ext) : null;
    }

    private static async Task<FetchedIcon?> TryFetchBestHtmlIconAsync(string host, CancellationToken ct)
    {
        List<string> htmlIcons = await TryDiscoverHtmlIconUrlsAsync(host, ct).ConfigureAwait(false);
        FetchedIcon? best = null;
        foreach (string iconUrl in htmlIcons)
        {
            FetchedIcon? img = await TryDownloadImageAsync(iconUrl, minBytes: 150, minDim: 24, ct).ConfigureAwait(false);
            if (img != null && img.MaxDim >= 64)
            {
                return img;
            }
            if (img != null && (best == null || img.MaxDim > best.MaxDim))
            {
                best = img;
            }
        }
        return best;
    }

    private static async Task<List<string>> TryDiscoverHtmlIconUrlsAsync(string host, CancellationToken ct)
    {
        var ranked = new List<(int Score, string Url)>();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMilliseconds(2600));

            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/");
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");

            using HttpResponseMessage resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new List<string>();
            }

            string? mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (mediaType != null && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                return new List<string>();
            }

            await using Stream stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            byte[] buffer = new byte[98304];
            int total = 0;
            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cts.Token).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
                string partial = Encoding.UTF8.GetString(buffer, 0, total);
                if (partial.Contains("</head>", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }

            string html = Encoding.UTF8.GetString(buffer, 0, total);
            Uri baseUri = resp.RequestMessage?.RequestUri ?? new Uri($"https://{host}/");

            foreach (Match m in LinkTagRegex().Matches(html))
            {
                string tag = m.Value;
                string rel = ExtractAttr(tag, "rel");
                if (string.IsNullOrEmpty(rel)) continue;

                bool isTouch = rel.Contains("apple-touch-icon", StringComparison.OrdinalIgnoreCase);
                bool isIcon = isTouch || rel.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Any(tok => tok.Equals("icon", StringComparison.OrdinalIgnoreCase));
                if (!isIcon) continue;

                string href = WebUtility.HtmlDecode(ExtractAttr(tag, "href"));
                if (string.IsNullOrWhiteSpace(href) ||
                    href.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                    href.Contains(".svg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!Uri.TryCreate(baseUri, href, out Uri? resolved) ||
                    (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps))
                {
                    continue;
                }

                int sizeScore = ParseMaxSizeScore(ExtractAttr(tag, "sizes"));
                int score = (isTouch ? 1000 : 0) + sizeScore;
                ranked.Add((score, resolved.AbsoluteUri));
            }
        }
        catch
        {
        }

        return ranked
            .OrderByDescending(x => x.Score)
            .Select(x => x.Url)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
    }

    private static async Task<FetchedIcon?> TryDownloadImageAsync(
        string url,
        int minBytes,
        int minDim,
        CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMilliseconds(2600));

            using HttpResponseMessage resp = await Client.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            byte[] data = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            if (data.Length < minBytes || data.Length > 2 * 1024 * 1024)
            {
                return null;
            }

            string? ext = DetectSupportedRasterExtension(data);
            if (ext == null)
            {
                return null;
            }

            int maxDim = 0;
            if (ext == ".png" && TryReadPngDimensions(data, out int w, out int h))
            {
                if (minDim > 0 && (w < minDim || h < minDim))
                {
                    return null;
                }
                maxDim = Math.Max(w, h);
            }
            else if (ext == ".ico")
            {
                maxDim = TryReadIcoMaxDimension(data);
                if (minDim > 0 && maxDim > 0 && maxDim < minDim)
                {
                    return null;
                }
            }

            return new FetchedIcon(data, ext, maxDim);
        }
        catch
        {
            return null;
        }
    }

    private static string? DetectSupportedRasterExtension(byte[] data)
    {
        if (data.Length >= 8 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
            data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
        {
            return ".png";
        }

        if (data.Length >= 4 && data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x01 && data[3] == 0x00)
        {
            return ".ico";
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ".jpg";
        }

        return null;
    }

    private static int TryReadIcoMaxDimension(byte[] data)
    {
        if (data.Length < 6)
        {
            return 0;
        }
        int count = data[4] | (data[5] << 8);
        int best = 0;
        for (int i = 0; i < count && i < 16; i++)
        {
            int offset = 6 + i * 16;
            if (offset + 2 > data.Length)
            {
                break;
            }
            int w = data[offset] == 0 ? 256 : data[offset];
            int h = data[offset + 1] == 0 ? 256 : data[offset + 1];
            int dim = Math.Max(w, h);
            if (dim > best)
            {
                best = dim;
            }
        }
        return best;
    }

    private static bool TryReadPngDimensions(byte[] data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 24 || data[12] != 'I' || data[13] != 'H' || data[14] != 'D' || data[15] != 'R')
        {
            return false;
        }

        width = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
        height = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
        return width > 0 && height > 0;
    }

    private static string? FindValidCachedFile(string host)
    {
        string safe = SanitizeFileName(host);
        foreach (string ext in new[] { ".png", ".ico", ".jpg" })
        {
            string candidate = Path.Combine(CacheDir, safe + ext);
            try
            {
                if (!File.Exists(candidate)) continue;
                var info = new FileInfo(candidate);
                if (info.Length >= 80 && DateTime.UtcNow - info.LastWriteTimeUtc < CacheTtl)
                {
                    return candidate;
                }
            }
            catch
            {
            }
        }
        return null;
    }

    private static string SaveToCache(string host, byte[] data, string ext)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            string safe = SanitizeFileName(host);
            string destPath = Path.Combine(CacheDir, safe + ext);
            string tempPath = destPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tempPath, data);
            File.Move(tempPath, destPath, overwrite: true);
            return destPath;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string? ExtractHost(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        string clean = input.Trim();
        if (!clean.Contains("://", StringComparison.Ordinal))
        {
            clean = "https://" + clean;
        }

        return Uri.TryCreate(clean, UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host.Trim().TrimEnd('.').ToLowerInvariant()
            : null;
    }

    private static IEnumerable<string> EnumerateCandidateHosts(string host)
    {
        yield return host;
        string[] parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 2)
        {
            string root = $"{parts[^2]}.{parts[^1]}";
            if (!root.Equals(host, StringComparison.OrdinalIgnoreCase))
            {
                yield return root;
            }
        }
    }

    private static string SanitizeFileName(string host)
    {
        var sb = new StringBuilder(host.Length);
        foreach (char c in host)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
        }
        return sb.ToString();
    }

    private static string ExtractAttr(string tag, string attrName)
    {
        Match m = Regex.Match(tag, $@"\b{attrName}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
        if (!m.Success) return string.Empty;
        return m.Groups[1].Success ? m.Groups[1].Value : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
    }

    private static int ParseMaxSizeScore(string sizesAttr)
    {
        if (string.IsNullOrWhiteSpace(sizesAttr)) return 0;
        int best = 0;
        foreach (Match m in SizePairRegex().Matches(sizesAttr))
        {
            if (int.TryParse(m.Groups[1].Value, out int w) && w > best)
            {
                best = w;
            }
        }
        return best;
    }

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTagRegex();

    [GeneratedRegex(@"(\d+)x(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SizePairRegex();
}
