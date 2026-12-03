using System.Security;
using System.Security.Principal;
using Microsoft.Win32;

namespace AioScreen;

/// <summary>
/// "Start with Windows" through a hidden scheduled task at sign-in (like MSI Center), so nothing shows in
/// Task Manager's Startup apps. No admin rights needed: the task runs as the signed-in user.
/// It starts the tray icon or the screen; the screen then starts the CPU temperature helper if it is wanted.
/// </summary>
internal static class Startup
{
    public const string TaskName = "AioScreen Start"; // not "AioScreen": that name is the folder of the CPU temperature task
    const string LegacyRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string LegacyValue = "AioScreen";

    public static bool IsEnabled() => SensorsHelper.Schtasks($"/Query /TN \"{TaskName}\"") == 0 || LegacyRunValue() != null;

    public static void Set(bool enabled, bool tray)
    {
        RemoveLegacy();
        if (enabled) CreateTask(tray);
        else SensorsHelper.Schtasks($"/Delete /TN \"{TaskName}\" /F");
    }

    /// <summary>An older version started through the Run key (visible in Startup apps): move it to the hidden task.</summary>
    public static void Upgrade(bool tray)
    {
        try
        {
            if (LegacyRunValue() == null) return;
            RemoveLegacy();
            CreateTask(tray);
            Log.Write("Start with Windows moved from the Run key to a hidden scheduled task");
        }
        catch (Exception e)
        {
            Log.Write("Could not update the start-with-Windows entry: " + e.Message);
        }
    }

    static void CreateTask(bool tray)
    {
        string user = WindowsIdentity.GetCurrent().Name;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>AIO Screen: starts the AIO screen display at sign-in. Turn it off in AIO Screen's settings.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <AllowHardTerminate>true</AllowHardTerminate>
                <Hidden>true</Hidden>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec><Command>{SecurityElement.Escape(Environment.ProcessPath!)}</Command><Arguments>{(tray ? "--tray" : "--background")}</Arguments></Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), "AioScreen-start-task.xml");
        File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
        try
        {
            int code = SensorsHelper.Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F");
            if (code != 0) Log.Write($"Start-with-Windows task could not be created (schtasks exit {code})");
        }
        finally
        {
            File.Delete(file);
        }
    }

    static string? LegacyRunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey);
        return key?.GetValue(LegacyValue) as string;
    }

    public static void RemoveLegacy()
    {
        using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, writable: true);
        key?.DeleteValue(LegacyValue, throwOnMissingValue: false);
    }
}
