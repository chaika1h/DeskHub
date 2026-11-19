using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace ViperControl.Services;

/// <summary>
/// Per-user self-install, no administrator rights needed: copies the exe to
/// %LOCALAPPDATA%\Programs\ViperControl, adds a Start menu shortcut (so Windows search
/// finds it) and an entry in Settings → Apps whose Uninstall runs "--uninstall".
/// </summary>
internal static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ViperControl";
    private const string DisplayName = "Viper Control";

    public static string InstallDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ViperControl");

    public static string InstalledExe { get; } = Path.Combine(InstallDir, "ViperControl.exe");

    private static string ShortcutPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), DisplayName + ".lnk");

    private static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViperControl");

    /// <summary>True when this process is the installed copy.</summary>
    public static bool IsRunningInstalled =>
        string.Equals(Path.GetFullPath(Environment.ProcessPath ?? string.Empty), InstalledExe, StringComparison.OrdinalIgnoreCase);

    public static bool IsInstalled => File.Exists(InstalledExe);

    /// <summary>Copies this exe into place and registers it. The installed copy must not be running.</summary>
    public static void Install()
    {
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("Can't find this program's file.");
        Directory.CreateDirectory(InstallDir);
        // A copy that has just exited can keep its file locked for a moment.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Copy(source, InstalledExe, overwrite: true);
                break;
            }
            catch (IOException) when (attempt < 15)
            {
                Thread.Sleep(200);
            }
        }
        CreateShortcut();
        WriteUninstallEntry();
    }

    /// <summary>Starts the installed copy; "--replace" makes it wait until this process has exited.</summary>
    public static void LaunchInstalled() =>
        Process.Start(new ProcessStartInfo(InstalledExe, "--replace") { UseShellExecute = false, WorkingDirectory = InstallDir });

    /// <summary>Removes everything the app put on this PC. The exe itself is deleted after this process exits.</summary>
    public static void Uninstall()
    {
        TryDo(() => StartupRegistration.Set(false));
        TryDo(() => File.Delete(ShortcutPath));
        TryDo(() => Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false));
        TryDo(() => Directory.Delete(DataDir, recursive: true));

        // A running exe can't delete itself: a hidden helper removes the folder a moment later.
        var dir = InstallDir;
        TryDo(() => Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{dir}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        }));
    }

    private static void WriteUninstallEntry()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", DisplayName);
        key.SetValue("DisplayIcon", InstalledExe + ",0");
        key.SetValue("DisplayVersion", typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
        key.SetValue("Publisher", DisplayName);
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{InstalledExe}\" --uninstall --quiet");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Max(1, new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
    }

    private static void CreateShortcut()
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(InstalledExe);
        link.SetWorkingDirectory(InstallDir);
        link.SetIconLocation(InstalledExe, 0);
        link.SetDescription("Battery and settings for the Razer Viper V3 HyperSpeed");
        Directory.CreateDirectory(Path.GetDirectoryName(ShortcutPath)!);
        ((IPersistFile)link).Save(ShortcutPath, true);
        Marshal.FinalReleaseComObject(link);
    }

    private static void TryDo(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or
                                       System.ComponentModel.Win32Exception)
        {
            // Best effort: leave anything that can't be removed rather than stopping.
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int maxPath, IntPtr findData, int flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int maxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int maxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int maxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int maxPath, out int iconIndex);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, int reserved);
        void Resolve(IntPtr hwnd, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
