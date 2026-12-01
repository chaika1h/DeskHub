using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace DeskHub.Services;

/// <summary>
/// Per-user self-install, no administrator rights needed: copies the exe to
/// %LOCALAPPDATA%\Programs\DeskHub, adds a Start menu shortcut (so Windows search
/// finds it), adds an entry in Settings → Apps whose Uninstall runs "--uninstall",
/// and cleans up any legacy ViperControl install on first install.
/// </summary>
internal static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeskHub";
    private const string LegacyUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ViperControl";
    private const string DisplayName = "DeskHub";

    public static string InstallDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeskHub");

    public static string InstalledExe { get; } = Path.Combine(InstallDir, "DeskHub.exe");

    private static string ShortcutPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), DisplayName + ".lnk");

    private static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskHub");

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
        CleanupLegacyViperControl();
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

    /// <summary>Removes legacy ViperControl Start Menu / Uninstall / Program files cleanly.</summary>
    private static void CleanupLegacyViperControl()
    {
        var legacyShortcut = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Viper Control.lnk");
        var legacyInstallDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ViperControl");

        TryDo(() => File.Delete(legacyShortcut));
        TryDo(() => Registry.CurrentUser.DeleteSubKeyTree(LegacyUninstallKey, throwOnMissingSubKey: false));
        TryDo(() =>
        {
            if (Directory.Exists(legacyInstallDir))
            {
                Directory.Delete(legacyInstallDir, recursive: true);
            }
        });
    }

    private static void WriteUninstallEntry()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", DisplayName);
        key.SetValue("DisplayIcon", InstalledExe + ",0");
        key.SetValue("DisplayVersion", typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "0.1.0");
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
        var link = (IShellLink)new ShellLink();
        try
        {
            link.SetPath(InstalledExe);
            link.SetWorkingDirectory(InstallDir);
            link.SetDescription("DeskHub — lightweight control for your PC peripherals");
            ((IPersistFile)link).Save(ShortcutPath, fRemember: false);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private static void TryDo(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
