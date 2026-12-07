using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

/// <summary>
/// Manages C:\Windows\System32\drivers\etc\hosts directly,
/// including UAC fallback, disk verification, and DNS cache flushing.
/// </summary>
public static class HostsService
{
    public const string DefaultWindowsHosts =
        "# Copyright (c) 1993-2009 Microsoft Corp.\r\n" +
        "#\r\n" +
        "# This is a sample HOSTS file used by Microsoft TCP/IP for Windows.\r\n" +
        "#\r\n" +
        "127.0.0.1       localhost\r\n" +
        "::1             localhost\r\n";

    public static string HostsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "System32", "drivers", "etc", "hosts");

    public readonly record struct HostsReadResult(bool Success, string Content, string? Error);
    public readonly record struct HostsWriteResult(bool Success, string? Error);

    public static HostsReadResult ReadHosts()
    {
        try
        {
            string hPath = HostsFilePath;
            string content = File.Exists(hPath)
                ? File.ReadAllText(hPath, Encoding.UTF8)
                : DefaultWindowsHosts;

            return new HostsReadResult(true, content, null);
        }
        catch (Exception ex)
        {
            return new HostsReadResult(false, DefaultWindowsHosts, ex.Message);
        }
    }

    public static string NormalizeLineEndings(string? content)
        => Regex.Replace(content ?? string.Empty, @"\r\n|\r|\n", "\r\n");

    public static async Task<HostsWriteResult> SaveHostsAsync(string newContent, bool allowElevationPrompt = true)
    {
        string hPath = HostsFilePath;
        // WinUI TextBox stores bare \r; normalize to Windows CRLF so DNS Client parses all lines reliably
        string normalized = NormalizeLineEndings(newContent);

        try
        {
            ClearBlockingAttributes(hPath);

            if (File.Exists(hPath))
            {
                string existingNormalized = NormalizeLineEndings(File.ReadAllText(hPath, Encoding.UTF8));
                if (string.Equals(existingNormalized, normalized, StringComparison.Ordinal))
                {
                    return new HostsWriteResult(true, null);
                }
            }

            await WriteHostsAtomicWithFallbackAsync(hPath, normalized, allowElevationPrompt).ConfigureAwait(false);
            if (!VerifyWrittenContent(hPath, normalized))
            {
                return new HostsWriteResult(
                    false,
                    "Файл hosts не обновился на диске (возможно, запись заблокирована защитником Windows или требуются права администратора)");
            }

            await ProcessRunner.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500).ConfigureAwait(false);
            return new HostsWriteResult(true, null);
        }
        catch (Exception ex)
        {
            return new HostsWriteResult(false, ex.Message);
        }
    }

    private static bool VerifyWrittenContent(string path, string expectedNormalized)
    {
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }
            string actual = NormalizeLineEndings(File.ReadAllText(path, Encoding.UTF8));
            return string.Equals(actual, expectedNormalized, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void ClearBlockingAttributes(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                FileAttributes attrs = File.GetAttributes(path);
                FileAttributes blocking = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
                if ((attrs & blocking) != 0)
                {
                    File.SetAttributes(path, attrs & ~blocking);
                }
            }
        }
        catch
        {
        }
    }

    private static async Task WriteHostsAtomicWithFallbackAsync(string targetPath, string content, bool allowElevationPrompt = true)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        try
        {
            ClearBlockingAttributes(targetPath);
            using (var fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.Read))
            using (var sw = new StreamWriter(fs, utf8NoBom))
            {
                sw.Write(content);
                sw.Flush();
                fs.Flush(flushToDisk: true);
            }
            return;
        }
        catch
        {
            if (!allowElevationPrompt)
            {
                throw new UnauthorizedAccessException("Требуются права администратора для автосохранения hosts.");
            }
        }

        // UAC elevation fallback via temp file copy
        string userTemp = Path.Combine(Path.GetTempPath(), $"zapret_hosts_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.tmp");
        try
        {
            File.WriteAllText(userTemp, content, utf8NoBom);
            bool elevatedOk = await ProcessRunner.RunElevatedAsync(
                "cmd.exe",
                $"/c attrib -r -h -s \"{targetPath}\" >nul 2>&1 & copy /y \"{userTemp}\" \"{targetPath}\"").ConfigureAwait(false);
            if (!elevatedOk)
            {
                throw new UnauthorizedAccessException("Недостаточно прав администратора для изменения файла hosts.");
            }
        }
        finally
        {
            try
            {
                if (File.Exists(userTemp))
                {
                    File.Delete(userTemp);
                }
            }
            catch
            {
            }
        }
    }
}
