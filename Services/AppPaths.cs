using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

/// <summary>
/// Resolves runtime directories (bin/, data/, data/lists/) alongside ZapretFK.exe
/// with Program Files fallback to %LOCALAPPDATA%\ZapretFK\data, and seeds required
/// fake payload binaries and domain lists cleanly.
/// </summary>
public static class AppPaths
{
    private static bool _initialized;
    private static readonly object InitLock = new();

    public static string BasePath { get; } = ResolveBasePath();
    public static string BinDir => Path.Combine(BasePath, "bin");
    public static string LuaDir => Path.Combine(BasePath, "lua");
    public static string BundledDataDir => Path.Combine(BasePath, "data");
    public static string WritableDataDir { get; } = ResolveWritableDataDir();
    public static string ListsDir => Path.Combine(WritableDataDir, "lists");
    public static string WinwsExePath => Path.Combine(BinDir, "winws.exe");
    public static string Winws2ExePath => Path.Combine(BinDir, "winws2.exe");
    public static bool HasAnyWinwsEngine => File.Exists(Winws2ExePath) || File.Exists(WinwsExePath);
    public static string StrategiesJsonPath =>
        File.Exists(Path.Combine(WritableDataDir, "flowseal-strategies.json"))
            ? Path.Combine(WritableDataDir, "flowseal-strategies.json")
            : Path.Combine(BundledDataDir, "flowseal-strategies.json");

    public static void EnsureRuntimeEnvironment(Action<string, LogLevel>? log = null)
    {
        lock (InitLock)
        {
            if (_initialized)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(BinDir);
                Directory.CreateDirectory(LuaDir);
                Directory.CreateDirectory(WritableDataDir);
                Directory.CreateDirectory(ListsDir);

                SyncBundledDataIfNeeded();
                SyncIpsetBackupNames();
                SeedDefaultListsIfMissing();
                AppendInitialEssentialDomainsOnce();
                SyncV1104AssetsOnce();
                EnsureFakeBins();

                _initialized = true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Ошибка инициализации среды выполнения: {ex.Message}", LogLevel.Warning);
            }
        }
    }

    public static void SyncIpsetBackupNames()
    {
        string backupTxt = Path.Combine(ListsDir, "ipset-all.backup.txt");
        string txtBackup = Path.Combine(ListsDir, "ipset-all.txt.backup");

        try
        {
            if (File.Exists(txtBackup) && !File.Exists(backupTxt))
            {
                File.Copy(txtBackup, backupTxt, overwrite: true);
            }
            else if (File.Exists(backupTxt) && !File.Exists(txtBackup))
            {
                File.Copy(backupTxt, txtBackup, overwrite: true);
            }
        }
        catch
        {
        }
    }

    public static void EnsureFakeBins()
    {
        byte[] tlsHello = [0x16, 0x03, 0x01, 0x02, 0x00, 0x01, 0x00, 0x01, 0xFC, 0x03, 0x03];
        var defaults = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["quic_initial_www_google_com.bin"] = new byte[620],
            ["quic_initial_www_google_com_2.bin"] = new byte[1250],
            ["quic_initial_www_google_com_3.bin"] = new byte[1200],
            ["tls_clienthello_www_google_com.bin"] = tlsHello,
            ["tls_clienthello_www_google_com_2.bin"] = tlsHello,
            ["tls_clienthello_www_google_com_3.bin"] = tlsHello,
            ["tls_clienthello_max_ru.bin"] = tlsHello,
            ["tls_clienthello_4pda_to.bin"] = tlsHello,
            ["ACTIVE_DISCORD_UDP.bin"] = new byte[1200],
            ["ACTIVE_GAME_UDP.bin"] = new byte[1250],
            ["stun.bin"] = new byte[100],
            ["stun2.bin"] = new byte[120]
        };

        foreach ((string name, byte[] payload) in defaults)
        {
            string target = Path.Combine(BinDir, name);
            if (!File.Exists(target))
            {
                try
                {
                    File.WriteAllBytes(target, payload);
                }
                catch
                {
                }
            }
        }
    }

    private static bool HasEngineInBin(string binDir)
        => File.Exists(Path.Combine(binDir, "winws2.exe")) || File.Exists(Path.Combine(binDir, "winws.exe"));

    private static string ResolveBasePath()
    {
        string appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (HasEngineInBin(Path.Combine(appDir, "bin")))
        {
            return appDir;
        }

        // Check parent folders in case executed from a nested folder
        DirectoryInfo? dir = new DirectoryInfo(appDir);
        for (int i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
        {
            if (HasEngineInBin(Path.Combine(dir.FullName, "bin")))
            {
                return dir.FullName;
            }
            if (HasEngineInBin(Path.Combine(dir.FullName, "Bundled", "bin")))
            {
                return Path.Combine(dir.FullName, "Bundled");
            }
        }

        return appDir;
    }

    private static string ResolveWritableDataDir()
    {
        string fallbackDir = Path.Combine(SettingsService.SettingsDirectoryPath, "data");
        if (BasePath.Contains("Program Files", StringComparison.OrdinalIgnoreCase))
        {
            return fallbackDir;
        }

        try
        {
            Directory.CreateDirectory(BundledDataDir);
            string probe = Path.Combine(BundledDataDir, ".perm_test");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return BundledDataDir;
        }
        catch
        {
            return fallbackDir;
        }
    }

    private static void SyncBundledDataIfNeeded()
    {
        if (string.Equals(BundledDataDir, WritableDataDir, StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(BundledDataDir))
        {
            return;
        }

        string bundledStrategies = Path.Combine(BundledDataDir, "flowseal-strategies.json");
        string writableStrategies = Path.Combine(WritableDataDir, "flowseal-strategies.json");
        if (File.Exists(bundledStrategies) && !File.Exists(writableStrategies))
        {
            File.Copy(bundledStrategies, writableStrategies, overwrite: false);
        }

        string bundledLua = Path.Combine(BasePath, "Bundled", "lua");
        if (!Directory.Exists(bundledLua))
        {
            DirectoryInfo? parent = new DirectoryInfo(BasePath).Parent;
            if (parent != null)
            {
                string alt = Path.Combine(parent.FullName, "Bundled", "lua");
                if (Directory.Exists(alt)) bundledLua = alt;
            }
        }
        if (Directory.Exists(bundledLua) && !string.Equals(bundledLua, LuaDir, StringComparison.OrdinalIgnoreCase))
        {
            foreach (string src in Directory.GetFiles(bundledLua, "*.lua"))
            {
                string dst = Path.Combine(LuaDir, Path.GetFileName(src));
                if (!File.Exists(dst))
                {
                    File.Copy(src, dst, overwrite: false);
                }
            }
        }

        string bundledLists = Path.Combine(BundledDataDir, "lists");
        if (!Directory.Exists(bundledLists))
        {
            return;
        }

        foreach (string src in Directory.GetFiles(bundledLists))
        {
            string dst = Path.Combine(ListsDir, Path.GetFileName(src));
            if (!File.Exists(dst))
            {
                File.Copy(src, dst, overwrite: false);
            }
        }
    }

    private static void SeedDefaultListsIfMissing()
    {
        var fallbackDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["list-general-user.txt"] = string.Empty,
            ["list-exclude-user.txt"] = "domain.example.abc\n",
            ["ipset-all.txt"] = "203.0.113.113/32\n",
            ["ipset-exclude-user.txt"] = "203.0.113.113/32\n",
            ["list-general.txt"] =
                "discord.com\ndiscord.gg\ndiscordapp.com\ndiscordapp.net\ndiscord.media\ndis.gd\n" +
                "youtube.com\nyoutu.be\ngooglevideo.com\nytimg.com\nggpht.com\n" +
                "epicgames.com\nroblox.com\nrocketleague.com\ncloudflare.com\n",
            ["list-exclude.txt"] = "*.ru\n*.su\nyandex.ru\nvk.com\nmail.ru\n",
            ["ipset-exclude.txt"] = "127.0.0.0/8\n10.0.0.0/8\n172.16.0.0/12\n192.168.0.0/16\n"
        };

        foreach ((string file, string content) in fallbackDefaults)
        {
            string dst = Path.Combine(ListsDir, file);
            if (!File.Exists(dst))
            {
                File.WriteAllText(dst, content);
            }
        }
    }

    private static void AppendInitialEssentialDomainsOnce()
    {
        string seedMarker = Path.Combine(WritableDataDir, ".essential_domains_seeded");
        if (File.Exists(seedMarker))
        {
            return;
        }

        string listGenPath = Path.Combine(ListsDir, "list-general.txt");
        if (!File.Exists(listGenPath))
        {
            return;
        }

        try
        {
            string cur = File.ReadAllText(listGenPath);
            var existing = new HashSet<string>(
                cur.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim()),
                StringComparer.OrdinalIgnoreCase);

            string[] required =
            [
                "epicgames.com", "epicgames.dev", "api.epicgames.dev", "ol.epicgames.com",
                "rocketleague.com", "psyonix.com", "amazonaws.com", "cloudfront.net",
                "google.com", "www.google.com", "google.ru", "www.google.ru", "googleapis.com",
                "googleusercontent.com", "gstatic.com", "www.gstatic.com", "fonts.googleapis.com",
                "fonts.gstatic.com", "accounts.google.com", "play.google.com", "mail.google.com",
                "gmail.com", "drive.google.com", "docs.google.com", "maps.google.com",
                "translate.google.com", "recaptcha.net", "google-analytics.com",
                "lh3.googleusercontent.com", "gvt1.com", "gvt2.com", "android.com",
                "appspot.com", "gemini.google.com", "deepmind.google",
                "rutor.info", "rutor.is", "rutor.org", "new-rutor.org", "new-rutor.info",
                "new-rutor.is", "rutor.live", "rutor.net", "rutor.lib", "zerutor.com",
                "zerutor.info", "free-rutor.org", "d.rutor.info", "d.rutor.is", "d.rutor.org",
                "bt.rutor.info", "bt.rutor.is", "bt.rutor.org", "bt2.rutor.org", "bt3.rutor.org",
                "bt4.rutor.org", "opentor.net", "opentor.org"
            ];

            string[] toAdd = required.Where(d => !existing.Contains(d)).ToArray();
            if (toAdd.Length > 0)
            {
                string prefix = cur.EndsWith('\n') || cur.Length == 0 ? string.Empty : "\n";
                File.AppendAllText(listGenPath, prefix + string.Join("\n", toAdd) + "\n");
            }

            File.WriteAllText(seedMarker, "1");
        }
        catch
        {
        }
    }

    /// <summary>
    /// Appends lines from sourceContent that do not already exist (case-insensitive) in targetFile.
    /// Returns the number of newly appended non-empty non-comment lines.
    /// </summary>
    public static int MergeMissingLinesIntoFile(string targetFile, string sourceContent)
    {
        if (string.IsNullOrWhiteSpace(sourceContent))
        {
            return 0;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            string existingRaw = File.Exists(targetFile) ? File.ReadAllText(targetFile) : string.Empty;
            var existing = new HashSet<string>(
                existingRaw.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith('#')),
                StringComparer.OrdinalIgnoreCase);

            var added = new List<string>();
            foreach (string rawLine in sourceContent.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                if (existing.Add(line))
                {
                    added.Add(line);
                }
            }

            if (added.Count == 0)
            {
                return 0;
            }

            string prefix = existingRaw.Length == 0 || existingRaw.EndsWith('\n') ? string.Empty : "\n";
            File.AppendAllText(targetFile, prefix + string.Join("\n", added) + "\n");
            return added.Count;
        }
        catch
        {
            return 0;
        }
    }

    private static void SyncV1104AssetsOnce()
    {
        string marker = Path.Combine(WritableDataDir, ".assets_v1104_synced");
        if (File.Exists(marker))
        {
            return;
        }

        try
        {
            foreach (string listFile in new[] { "list-general.txt", "list-google.txt", "list-exclude.txt", "ipset-exclude.txt" })
            {
                string bundled = Path.Combine(BundledDataDir, "lists", listFile);
                string writable = Path.Combine(ListsDir, listFile);
                if (File.Exists(bundled) && !string.Equals(bundled, writable, StringComparison.OrdinalIgnoreCase))
                {
                    MergeMissingLinesIntoFile(writable, File.ReadAllText(bundled));
                }
            }

            string bundledBackup = Path.Combine(BundledDataDir, "lists", "ipset-all.txt.backup");
            string writableTxtBackup = Path.Combine(ListsDir, "ipset-all.txt.backup");
            string writableBackupTxt = Path.Combine(ListsDir, "ipset-all.backup.txt");
            if (File.Exists(bundledBackup) && !string.Equals(bundledBackup, writableTxtBackup, StringComparison.OrdinalIgnoreCase))
            {
                long bundledLen = new FileInfo(bundledBackup).Length;
                if (!File.Exists(writableTxtBackup) || new FileInfo(writableTxtBackup).Length < bundledLen)
                {
                    File.Copy(bundledBackup, writableTxtBackup, overwrite: true);
                    File.Copy(bundledBackup, writableBackupTxt, overwrite: true);
                }
            }

            string writableStrategies = Path.Combine(WritableDataDir, "flowseal-strategies.json");
            if (File.Exists(writableStrategies))
            {
                string raw = File.ReadAllText(writableStrategies);
                string fixedStr = raw
                    .Replace("--dpi-desync-cutoff=n2 --dpi-desync-cutoff=n2", "--dpi-desync-cutoff=n2", StringComparison.Ordinal)
                    .Replace("--dpi-desync-cutoff=n2 --dpi-desync-cutoff=n4", "--dpi-desync-cutoff=n4", StringComparison.Ordinal);
                if (!string.Equals(raw, fixedStr, StringComparison.Ordinal))
                {
                    File.WriteAllText(writableStrategies, fixedStr);
                }
            }

            File.WriteAllText(marker, "1");
        }
        catch
        {
        }
    }
}
