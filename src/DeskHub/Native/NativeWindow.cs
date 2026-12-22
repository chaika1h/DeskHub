using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace DeskHub.Native;

/// <summary>
/// A plain Win32 window for the tray icon and on-screen toasts. WPF's HwndSource would do the same job,
/// but it starts WPF's renderer, which keeps Direct3D 9 loaded and blocks NVIDIA Advanced Optimus switching.
/// Messages arrive on the thread that created the window, which must run a <see cref="Dispatcher"/>.
/// </summary>
internal sealed class NativeWindow : IDisposable
{
    public const int WS_POPUP = unchecked((int)0x80000000);

    private const int WM_DPICHANGED = 0x02E0;

    /// <summary>Handles a message and returns its result, or null for Windows' default handling.</summary>
    public delegate IntPtr? MessageHandler(int message, IntPtr wParam, IntPtr lParam);

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly MessageHandler _handler;
    // Windows only holds a raw function pointer, so the delegate must be kept alive here.
    private readonly WndProc _wndProc;
    private readonly string _className;
    private readonly IntPtr _module;

    public NativeWindow(string title, int style, int exStyle, MessageHandler handler)
    {
        _handler = handler;
        _wndProc = OnMessage;
        _className = $"DeskHub.{title}.{Guid.NewGuid():N}";
        _module = GetModuleHandle(null);

        var windowClass = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _module,
            lpszClassName = _className,
        };
        if (RegisterClassEx(ref windowClass) == 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }

        Handle = CreateWindowEx(exStyle, _className, title, style, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, _module, IntPtr.Zero);
        if (Handle == IntPtr.Zero)
        {
            var error = Marshal.GetLastPInvokeError();
            UnregisterClass(_className, _module);
            throw new System.ComponentModel.Win32Exception(error);
        }
    }

    public IntPtr Handle { get; private set; }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (_handler(message, wParam, lParam) is { } result)
            {
                return result;
            }
        }
        catch (Exception ex)
        {
            // An exception must not unwind through Windows' own frames, so report it from the dispatcher instead.
            var captured = ExceptionDispatchInfo.Capture(ex);
            _dispatcher.BeginInvoke(() => captured.Throw());
            return IntPtr.Zero;
        }
        return message == WM_DPICHANGED ? IntPtr.Zero : DefWindowProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }
        DestroyWindow(Handle);
        Handle = IntPtr.Zero;
        UnregisterClass(_className, _module);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClass(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
