using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using ZapretFK.ViewModels;

namespace ZapretFK.Services;

/// <summary>
/// Manages Windows autostart via HKCU\...\Run (so Zapret FK appears in Task Manager -> Startup apps),
/// Start Menu shortcut creation (enabling Pin to Start / Pin to Taskbar),
/// and `zapret` Windows service Start mode (Automatic vs Manual).
/// </summary>
public static class AutostartService
{
    private const string TaskName = "ZapretFK";
    private const string AppUserModelId = "ZapretFK.App";
    private const string RunRegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private static readonly string[] LegacyRunValues =
        ["ZapretFK", "com.zapret.fk", "electron.app.Electron", "electron.app.Zapret FK"];

    public static async Task<bool> GetAppAutostartAsync()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegSubKey);
            if (key?.GetValue(TaskName) != null)
            {
                return !IsDisabledInStartupApproved(TaskName);
            }
        }
        catch
        {
        }

        CommandResult sch = await ProcessRunner.RunHiddenAsync(
            "schtasks.exe",
            $"/query /tn \"{TaskName}\"",
            2500).ConfigureAwait(false);
        return sch.Ok;
    }

    public static async Task<bool> SetAppAutostartAsync(bool enable, bool startMinimized, Action<string, LogLevel>? log = null)
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return false;
        }

        string appArgs = startMinimized ? "--autostart --tray" : "--autostart";

        // Remove legacy Task Scheduler entry so Task Manager Startup apps is the single source of truth
        await ProcessRunner.RunHiddenAsync("schtasks.exe", $"/delete /tn \"{TaskName}\" /f", 3000).ConfigureAwait(false);

        if (!enable)
        {
            CleanupRunRegistryValues();
            log?.Invoke("Автозапуск приложения Zapret FK отключён", LogLevel.Info);
            return false;
        }

        try
        {
            CleanupRunRegistryValues();
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunRegSubKey, writable: true);
            key.SetValue(TaskName, $"\"{exePath}\" {appArgs}", RegistryValueKind.String);
            ClearStartupApprovedDisableFlag(TaskName);

            log?.Invoke($"Автозапуск приложения включён в автозагрузке Windows{(startMinimized ? " (в трей)" : "")}", LogLevel.Success);
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка настройки автозапуска: {ex.Message}", LogLevel.Warning);
            return false;
        }
    }

    public static async Task SyncAutostartRegistrationAsync(bool enabledInSettings, bool startMinimized)
    {
        if (!enabledInSettings)
        {
            return;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegSubKey);
            if (key?.GetValue(TaskName) != null)
            {
                return;
            }
        }
        catch
        {
        }

        // Migrate legacy Task Scheduler entry to HKCU\...\Run so it shows up in Task Manager
        CommandResult sch = await ProcessRunner.RunHiddenAsync("schtasks.exe", $"/query /tn \"{TaskName}\"", 2000).ConfigureAwait(false);
        if (sch.Ok)
        {
            await SetAppAutostartAsync(true, startMinimized).ConfigureAwait(false);
        }
    }

    public static void EnsureStartMenuShortcut()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return;
            }

            string programsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Start Menu", "Programs");
            Directory.CreateDirectory(programsDir);

            string shortcutPath = Path.Combine(programsDir, "Zapret FK.lnk");
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app-icon.ico");
            if (!File.Exists(iconPath))
            {
                iconPath = exePath;
            }

            var link = (IShellLinkW)new ShellLinkCoClass();
            link.SetPath(exePath);
            link.SetWorkingDirectory(Path.GetDirectoryName(exePath) ?? string.Empty);
            link.SetDescription("Zapret FK — менеджер обхода DPI");
            link.SetIconLocation(iconPath, 0);

            if (link is IPropertyStore propStore)
            {
                var pkey = new PROPERTYKEY
                {
                    fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                    pid = 5 // System.AppUserModel.ID
                };
                var pv = PROPVARIANT.FromString(AppUserModelId);
                try
                {
                    propStore.SetValue(ref pkey, ref pv);
                    propStore.Commit();
                }
                finally
                {
                    PropVariantClear(ref pv);
                }
            }

            if (link is IPersistFile persistFile)
            {
                persistFile.Save(shortcutPath, true);
            }

            Marshal.ReleaseComObject(link);
        }
        catch
        {
        }
    }

    public static bool GetWinwsAutostart(bool fallback = true)
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(WinwsService.ServiceRegistrySubKey);
            if (key?.GetValue("Start") is int startVal)
            {
                return startVal == 2;
            }
        }
        catch
        {
        }
        return fallback;
    }

    public static async Task SetWinwsAutostartAsync(bool enable, Action<string, LogLevel>? log = null)
    {
        int startDword = enable ? 2 : 3;
        bool updated = false;
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(WinwsService.ServiceRegistrySubKey, writable: true);
            if (key != null)
            {
                key.SetValue("Start", startDword, RegistryValueKind.DWord);
                updated = true;
            }
        }
        catch
        {
        }

        CommandResult scRes = await ProcessRunner.RunHiddenAsync(
            "sc.exe",
            $"config {WinwsService.ServiceName} start= {(enable ? "auto" : "demand")}",
            3000).ConfigureAwait(false);

        if (updated || scRes.Ok)
        {
            log?.Invoke($"Автозапуск службы winws переключён в {(enable ? "auto" : "demand")}", LogLevel.Info);
        }
    }

    private static bool IsDisabledInStartupApproved(string valueName)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupApprovedSubKey);
            if (key?.GetValue(valueName) is byte[] raw && raw.Length >= 1)
            {
                return raw[0] != 0x02 && raw[0] != 0x06;
            }
        }
        catch
        {
        }
        return false;
    }

    private static void ClearStartupApprovedDisableFlag(string valueName)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupApprovedSubKey, writable: true);
            key?.SetValue(valueName, new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        }
        catch
        {
        }
    }

    private static void CleanupRunRegistryValues()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunRegSubKey, writable: true);
            if (key != null)
            {
                foreach (string name in LegacyRunValues)
                {
                    if (key.GetValue(name) != null)
                    {
                        key.DeleteValue(name, throwOnMissingValue: false);
                    }
                }
            }

            using RegistryKey? approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedSubKey, writable: true);
            if (approvedKey != null)
            {
                foreach (string name in LegacyRunValues)
                {
                    if (approvedKey.GetValue(name) != null)
                    {
                        approvedKey.DeleteValue(name, throwOnMissingValue: false);
                    }
                }
            }
        }
        catch
        {
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
        int Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr p;
        public IntPtr p2;

        public static PROPVARIANT FromString(string value) => new()
        {
            vt = 31, // VT_LPWSTR
            p = Marshal.StringToCoTaskMemUni(value)
        };
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);
}
