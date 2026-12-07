using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretFK.Services;

public readonly record struct CommandResult(bool Ok, int ExitCode, string StdOut, string StdErr);

/// <summary>
/// Shared helper for hidden CLI process execution, UAC elevation checks, and admin relaunch.
/// </summary>
public static class ProcessRunner
{
    public static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRelaunchAsAdmin(string[]? args = null)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return false;
            }

            IEnumerable<string> rawArgs = args ?? Environment.GetCommandLineArgs().Skip(1);
            string argString = string.Join(" ", rawArgs.Select(QuoteArg));

            var psi = new ProcessStartInfo(exePath, argString)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory
            };

            Process? started = Process.Start(psi);
            return started != null;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<CommandResult> RunHiddenAsync(
        string fileName,
        string arguments,
        int timeoutMs = 5000,
        Encoding? encoding = null,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? Encoding.UTF8,
            StandardErrorEncoding = encoding ?? Encoding.UTF8
        };

        try
        {
            using var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                return new CommandResult(false, -1, string.Empty, "Failed to start process");
            }

            Task<string> outTask = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> errTask = process.StandardError.ReadToEndAsync(ct);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(Math.Max(500, timeoutMs));

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: false); } catch { }
                return new CommandResult(false, -1, string.Empty, "Timed out");
            }

            string stdOut = (await outTask.ConfigureAwait(false)).Trim();
            string stdErr = (await errTask.ConfigureAwait(false)).Trim();
            return new CommandResult(process.ExitCode == 0, process.ExitCode, stdOut, stdErr);
        }
        catch (Exception ex)
        {
            return new CommandResult(false, -1, string.Empty, ex.Message);
        }
    }

    public static async Task<bool> RunElevatedAsync(string fileName, string arguments, int timeoutMs = 15000)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using Process? p = Process.Start(psi);
            if (p == null)
            {
                return false;
            }

            using var cts = new CancellationTokenSource(Math.Max(1000, timeoutMs));
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string QuoteArg(string arg)
    {
        if (string.IsNullOrEmpty(arg))
        {
            return "\"\"";
        }
        return arg.IndexOfAny([' ', '\t', '"']) >= 0
            ? $"\"{arg.Replace("\"", "\\\"")}\""
            : arg;
    }
}
