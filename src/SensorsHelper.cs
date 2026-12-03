using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using AioScreen.Sensors;

namespace AioScreen;

/// <summary>
/// "AioScreen.exe --sensors": the small admin helper that reads the CPU temperature through PawnIO once a second
/// and shares it read-only with the screen. Started at sign-in by a scheduled task (no admin prompt each time).
/// "--install-sensors" / "--remove-sensors" (run as admin, once) create or delete that task.
/// </summary>
internal static class SensorsHelper
{
    public const string TaskName = @"AioScreen\CPU temperature";

    public static int Run()
    {
        using var single = new Mutex(true, @"Local\AioScreen.Sensors", out bool owned);
        if (!owned) return 0;
        if (!IsAdmin())
        {
            Log.Write("CPU temperature helper: not started as admin, PawnIO would refuse it.");
            return 5;
        }

        using var share = new CpuTempShare.Writer();
        using var exit = CpuTempShare.CreateExitEvent();
        Log.Write("CPU temperature helper started");

        AmdTemp? amd = null;
        AmdTemp.Status? lastStatus = null;
        try
        {
            while (true)
            {
                var status = AmdTemp.Status.Ok;
                double? tctl = null;
                List<double> ccds = new();
                try
                {
                    amd ??= AmdTemp.Open(out status);
                    if (amd != null)
                    {
                        tctl = amd.ReadTctl();
                        ccds = amd.ReadCcds();
                        status = AmdTemp.Status.Ok;
                    }
                }
                catch (Exception e)
                {
                    status = AmdTemp.Status.ReadFailed;
                    if (lastStatus != status) Log.Write("CPU temperature read failed: " + e.Message);
                    amd?.Dispose();
                    amd = null;
                }
                if (status != lastStatus)
                {
                    Log.Write(status == AmdTemp.Status.Ok
                        ? $"CPU temperature OK: {tctl:0.0} °C (chiplets: {string.Join(", ", ccds.Select(c => c.ToString("0.0")))})"
                        : "CPU temperature unavailable: " + status);
                    lastStatus = status;
                }
                share.Write(status, tctl, ccds);
                // Once a second; when PawnIO is missing, retry every 15 s (still refreshing the block so the screen knows why).
                if (exit.WaitOne(amd != null ? 1000 : 15000)) break;
            }
        }
        finally
        {
            amd?.Dispose();
            Log.Write("CPU temperature helper stopped");
        }
        return 0;
    }

    static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // ---- scheduled task -------------------------------------------------------------------------

    /// <summary>Creates the on-demand task (no trigger: the screen starts it) and starts it now. Must run as admin.</summary>
    public static int Install()
    {
        if (!IsAdmin()) return 5;
        string user = WindowsIdentity.GetCurrent().Name;
        string exe = Environment.ProcessPath!;
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>AIO Screen: reads the CPU temperature through PawnIO for the AIO screen. Remove it from AIO Screen's settings.</Description>
                <SecurityDescriptor>D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;AU)</SecurityDescriptor>
              </RegistrationInfo>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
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
                <Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--sensors</Arguments></Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), "AioScreen-sensors-task.xml");
        File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
        try
        {
            int code = Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F");
            Log.Write($"CPU temperature task created (schtasks exit {code})");
            if (code != 0) return code;
            return Schtasks($"/Run /TN \"{TaskName}\"");
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Stops the helper and deletes the task. Must run as admin.</summary>
    public static int Remove()
    {
        Ipc.Signal(CpuTempShare.ExitEventName);
        int code = Schtasks($"/Delete /TN \"{TaskName}\" /F");
        Log.Write($"CPU temperature task removed (schtasks exit {code})");
        return code;
    }

    /// <summary>Called by the screen: starts the helper through its task if it is not running (no admin needed).</summary>
    public static void StartTask()
    {
        try { Schtasks($"/Run /TN \"{TaskName}\"", wait: false); }
        catch (Exception e) { Log.Write("Could not start the CPU temperature helper: " + e.Message); }
    }

    /// <summary>Runs "--install-sensors" or "--remove-sensors" as admin (Windows asks once). False if refused.</summary>
    public static bool RunElevated(string arg) => RunElevated(arg, Environment.ProcessPath!);

    /// <summary>Same, from a given copy of the app (the task records that path).</summary>
    public static bool RunElevated(string arg, string exe)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, arg) { UseShellExecute = true, Verb = "runas" });
            if (p == null) return false;
            p.WaitForExit(30000);
            return p.HasExited && p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // "No" on the admin prompt
        }
    }

    public static int Schtasks(string args, bool wait = true)
    {
        using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        if (!wait) return 0;
        p.WaitForExit(15000);
        return p.HasExited ? p.ExitCode : -1;
    }
}
