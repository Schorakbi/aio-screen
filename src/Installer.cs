using System.Diagnostics;
using Microsoft.Win32;

namespace AioScreen;

/// <summary>
/// Installs the app for the current user (no admin rights): %LOCALAPPDATA%\Programs\AioScreen, a Start menu shortcut,
/// an entry in Settings > Apps, and the hidden start-with-Windows task. Running a newer AioScreen.exe from anywhere
/// offers to update the installed one. Settings and logs stay in %APPDATA% / %LOCALAPPDATA%\AioScreen.
/// </summary>
internal static class Installer
{
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AioScreen";

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AioScreen");
    public static string Exe => Path.Combine(Dir, "AioScreen.exe");
    static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "AIO Screen.lnk");

    public static bool IsInstalledCopy =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath!), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);

    static Version ThisVersion => typeof(Installer).Assembly.GetName().Version ?? new Version(0, 0);

    static Version? InstalledVersion =>
        File.Exists(Exe) && Version.TryParse(FileVersionInfo.GetVersionInfo(Exe).FileVersion, out var v) ? v : null;

    /// <summary>Started from a downloaded copy: offer to install or update. True when the installed copy took over.</summary>
    public static bool Offer()
    {
        if (IsInstalledCopy) return false;
        var installed = InstalledVersion;
        string question = installed == null
            ? "Install AIO Screen on this PC?\n\nIt is copied to your user folder (no admin rights needed), gets a Start menu " +
              "shortcut and an entry in Settings > Apps, and starts with Windows.\n\nNo: just run this copy."
            : installed < ThisVersion
                ? $"Update the installed AIO Screen {installed.ToString(3)} to {ThisVersion.ToString(3)}?\n\nNo: just run this copy."
                : $"AIO Screen {installed.ToString(3)} is already installed. Open it?\n\nNo: just run this copy.";
        if (MessageBox.Show(question, "AIO Screen", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
        if (installed != null && installed >= ThisVersion)
        {
            Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false });
            return true;
        }
        return Install(openSettings: true, fresh: installed == null);
    }

    /// <summary>Copies this exe into place (stopping the running copy first), sets up shortcut, Apps entry and startup.</summary>
    public static bool Install(bool openSettings, bool fresh)
    {
        bool wasStartingWithWindows = Startup.IsEnabled();
        StopAll();
        try
        {
            Directory.CreateDirectory(Dir);
            if (!IsInstalledCopy) CopyWithRetry(Environment.ProcessPath!, Exe);
        }
        catch (Exception e)
        {
            MessageBox.Show("AIO Screen could not be copied to\n" + Exe + "\n\n" + e.Message, "AIO Screen", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        CreateShortcut();
        RegisterApp();
        var s = AppSettings.Load();
        RunInstalled("--set-startup " + (fresh || wasStartingWithWindows ? "on" : "off"));
        if (s.CpuTempHelper && !HelperTaskPointsHere() && !SensorsHelper.RunElevated("--install-sensors", Exe))
            Log.Write("The CPU temperature task could not be moved to the new location (admin prompt refused or failed)");
        Log.Write($"Installed {ThisVersion.ToString(3)} in {Dir}");

        if (openSettings) Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false });
        else if (s.ScreenOn) Process.Start(new ProcessStartInfo(Exe, s.ShowTrayIcon ? "--tray" : "--background") { UseShellExecute = false });
        return true;
    }

    public static int Uninstall()
    {
        if (MessageBox.Show("Uninstall AIO Screen?\n\nThe screen, the start-with-Windows task and the CPU temperature task are removed. " +
                            "Your settings stay in %APPDATA%\\AioScreen.", "AIO Screen", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return 1;
        StopAll();
        Startup.Set(false, false);
        if (SensorsHelper.Schtasks($"/Query /TN \"{SensorsHelper.TaskName}\"") == 0) SensorsHelper.RunElevated("--remove-sensors", Environment.ProcessPath!);
        try { File.Delete(Shortcut); } catch { }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        Log.Write("Uninstalled");
        // The running exe can't delete its own folder: a hidden command does it once this process has exited.
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{Dir}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        });
        return 0;
    }

    /// <summary>Asks every running part to close and waits for them (up to 10 s).</summary>
    public static void StopAll()
    {
        Ipc.Signal(Ipc.EditorExit);
        Ipc.Signal(Ipc.TrayExit);
        Ipc.Signal(Ipc.ScreenExit);
        Ipc.Signal(Sensors.CpuTempShare.ExitEventName);
        int me = Environment.ProcessId;
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until && Process.GetProcessesByName("AioScreen").Any(p => p.Id != me)) Thread.Sleep(200);
    }

    /// <summary>True when the CPU temperature task already runs this installed exe (then no admin prompt is needed).</summary>
    static bool HelperTaskPointsHere()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{SensorsHelper.TaskName}\" /XML")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            })!;
            string xml = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return xml.Contains(Exe, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static void CopyWithRetry(string from, string to)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Copy(from, to, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(250); // a closing copy may hold the file for a moment
            }
        }
    }

    static void RunInstalled(string args)
    {
        using var p = Process.Start(new ProcessStartInfo(Exe, args) { UseShellExecute = false, CreateNoWindow = true });
        p?.WaitForExit(15000);
    }

    static void CreateShortcut()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic link = shell.CreateShortcut(Shortcut);
            link.TargetPath = Exe;
            link.WorkingDirectory = Dir;
            link.Description = "AIO Screen settings";
            link.IconLocation = Exe + ",0";
            link.Save();
        }
        catch (Exception e)
        {
            Log.Write("Start menu shortcut could not be created: " + e.Message);
        }
    }

    static void RegisterApp()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "AIO Screen");
        key.SetValue("DisplayVersion", ThisVersion.ToString(3));
        key.SetValue("Publisher", "AIO Screen (open source)");
        key.SetValue("DisplayIcon", Exe);
        key.SetValue("InstallLocation", Dir);
        key.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
        key.SetValue("URLInfoAbout", "https://github.com/Schorakbi/aio-screen");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024), RegistryValueKind.DWord);
    }
}
