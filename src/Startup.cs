using Microsoft.Win32;

namespace AioScreen;

/// <summary>"Start with Windows" through the current user's Run key (no admin rights needed): the screen, plus the tray app if its icon is on. No window opens.</summary>
internal static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "AioScreen";

    static string Command(bool tray) => $"\"{Environment.ProcessPath}\" " + (tray ? "--tray" : "--background");

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled, bool tray)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command(tray));
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Keeps an existing entry in line with this version and the tray setting (an old entry would open the settings window at every start).</summary>
    public static void Upgrade(bool tray)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue(ValueName) is string value && value != Command(tray)) key.SetValue(ValueName, Command(tray));
        }
        catch (Exception e)
        {
            Log.Write("Could not update the start-with-Windows entry: " + e.Message);
        }
    }
}
