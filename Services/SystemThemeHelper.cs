using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ZapretFK.Services;

/// <summary>
/// Reads Windows app theme and configures uxtheme PreferredAppMode for dark-aware native Win32 dialogs.
/// </summary>
public static class SystemThemeHelper
{
    private const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsWindowsAppsDarkTheme()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey);
            if (key?.GetValue("AppsUseLightTheme") is int regVal)
            {
                return regVal == 0;
            }
        }
        catch
        {
        }

        return true;
    }

    public static void SetPreferredMenuTheme(bool isDark, IntPtr ownerHwnd = default)
    {
        try
        {
            // 2 = ForceDark, 3 = ForceLight, 1 = AllowDark
            SetPreferredAppMode(isDark ? 2 : 3);
            if (ownerHwnd != IntPtr.Zero)
            {
                AllowDarkModeForWindow(ownerHwnd, isDark);
            }
            FlushMenuThemes();
        }
        catch
        {
        }
    }

    public static void EnableDarkAwareNativeUi()
    {
        try
        {
            // 1 = AllowDark (adapts to app theme / Windows mode)
            SetPreferredAppMode(1);
            FlushMenuThemes();
        }
        catch
        {
        }
    }

    [DllImport("uxtheme.dll", EntryPoint = "#133")]
    private static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();
}
