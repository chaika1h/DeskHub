using System.Runtime.InteropServices;

namespace DeskHub.Native;

/// <summary>Message boxes for the tray process, which can't use WPF's.</summary>
internal static class NativeMessageBox
{
    private const uint MB_YESNO = 0x4;
    private const uint MB_ICONERROR = 0x10;
    private const uint MB_ICONQUESTION = 0x20;
    private const uint MB_ICONWARNING = 0x30;
    private const uint MB_SETFOREGROUND = 0x10000;
    private const int IDYES = 6;

    public static void ShowError(string text) => Show(text, MB_ICONERROR);

    public static void ShowWarning(string text) => Show(text, MB_ICONWARNING);

    public static bool Ask(string question) => Show(question, MB_YESNO | MB_ICONQUESTION) == IDYES;

    private static int Show(string text, uint type) => MessageBox(IntPtr.Zero, text, "DeskHub", type | MB_SETFOREGROUND);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
