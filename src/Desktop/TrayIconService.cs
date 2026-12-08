using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace XXB.Desktop;

internal sealed class TrayIconService : IDisposable
{
    private const uint NimAdd = 0x00000000;
    private const uint NimDelete = 0x00000002;
    private const uint NimSetFocus = 0x00000003;
    private const uint NimSetVersion = 0x00000004;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifGuid = 0x00000020;
    private const uint NifShowTip = 0x00000080;
    private const uint NotifyIconVersion4 = 4;
    private const uint TrayCallbackMessage = 0x8001;
    private const uint WmNull = 0x0000;
    private const uint WmContextMenu = 0x007B;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmLButtonDoubleClick = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint NinSelect = 0x0400;
    private const uint NinKeySelect = 0x0401;
    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCommand = 0x0100;
    private const uint ShowCommand = 1;
    private const uint ExitCommand = 2;

    private static readonly Guid IconGuid = new("e95a6073-65dd-4fc6-93ad-5a7c7af4c837");
    private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    private readonly Window window;
    private readonly Action restoreWindow;
    private readonly Action exitApplication;
    private HwndSource? source;
    private IntPtr windowHandle;
    private IntPtr iconHandle;
    private bool ownsIconHandle;
    private bool iconAdded;
    private bool usesVersion4;
    private bool disposed;

    public TrayIconService(Window window, Action restoreWindow, Action exitApplication)
    {
        this.window = window;
        this.restoreWindow = restoreWindow;
        this.exitApplication = exitApplication;
        window.SourceInitialized += OnSourceInitialized;
    }

    public bool IsAvailable => iconAdded;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        window.SourceInitialized -= OnSourceInitialized;
        windowHandle = new WindowInteropHelper(window).Handle;
        if (windowHandle == IntPtr.Zero)
            return;

        source = HwndSource.FromHwnd(windowHandle);
        if (source is null)
            return;

        source.AddHook(OnWindowMessage);
        iconHandle = LoadApplicationIcon(out ownsIconHandle);
        AddIcon();
    }

    private IntPtr OnWindowMessage(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (TaskbarCreatedMessage != 0 && unchecked((uint)message) == TaskbarCreatedMessage)
        {
            AddIcon();
            handled = true;
        }
        else if (unchecked((uint)message) == TrayCallbackMessage)
        {
            HandleTrayCallback(lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void AddIcon()
    {
        if (disposed || windowHandle == IntPtr.Zero || iconHandle == IntPtr.Zero)
            return;

        var data = CreateNotifyIconData();
        iconAdded = ShellNotifyIcon(NimAdd, ref data);
        usesVersion4 = false;
        if (!iconAdded)
        {
            Debug.WriteLine("Could not add the XXB notification area icon.");
            return;
        }

        data.Version = NotifyIconVersion4;
        usesVersion4 = ShellNotifyIcon(NimSetVersion, ref data);
    }

    private void HandleTrayCallback(IntPtr lParam)
    {
        var callbackEvent = usesVersion4
            ? unchecked((uint)lParam.ToInt64() & 0xFFFF)
            : unchecked((uint)lParam.ToInt64());

        switch (callbackEvent)
        {
            case WmLButtonUp:
            case WmLButtonDoubleClick:
            case NinSelect:
            case NinKeySelect:
                restoreWindow();
                break;
            case WmContextMenu:
            case WmRButtonUp:
                ShowContextMenu();
                break;
        }
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
            return;

        try
        {
            if (!AppendMenu(menu, MfString, ShowCommand, "显示主窗口") ||
                !AppendMenu(menu, MfSeparator, 0, null) ||
                !AppendMenu(menu, MfString, ExitCommand, "退出"))
            {
                return;
            }

            if (!GetCursorPos(out var position))
                return;

            SetForegroundWindow(windowHandle);
            var command = TrackPopupMenu(
                menu,
                TpmRightButton | TpmReturnCommand,
                position.X,
                position.Y,
                0,
                windowHandle,
                IntPtr.Zero);
            PostMessage(windowHandle, WmNull, IntPtr.Zero, IntPtr.Zero);

            var data = CreateNotifyIconData();
            ShellNotifyIcon(NimSetFocus, ref data);

            if (command == ShowCommand)
                restoreWindow();
            else if (command == ExitCommand)
                exitApplication();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private NotifyIconData CreateNotifyIconData() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        WindowHandle = windowHandle,
        Id = 1,
        Flags = NifMessage | NifIcon | NifTip | NifGuid | NifShowTip,
        CallbackMessage = TrayCallbackMessage,
        Icon = iconHandle,
        Tip = "XXB",
        ItemGuid = IconGuid
    };

    private static IntPtr LoadApplicationIcon(out bool ownsHandle)
    {
        ownsHandle = false;
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            ExtractIconEx(processPath, 0, out var largeIcon, out var smallIcon, 1) > 0)
        {
            if (smallIcon != IntPtr.Zero)
            {
                if (largeIcon != IntPtr.Zero)
                    DestroyIcon(largeIcon);
                ownsHandle = true;
                return smallIcon;
            }

            if (largeIcon != IntPtr.Zero)
            {
                ownsHandle = true;
                return largeIcon;
            }
        }

        return LoadIcon(IntPtr.Zero, new IntPtr(32512));
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        window.SourceInitialized -= OnSourceInitialized;
        source?.RemoveHook(OnWindowMessage);
        source = null;

        if (windowHandle != IntPtr.Zero)
        {
            var data = CreateNotifyIconData();
            ShellNotifyIcon(NimDelete, ref data);
        }
        iconAdded = false;

        if (ownsIconHandle && iconHandle != IntPtr.Zero)
            DestroyIcon(iconHandle);
        iconHandle = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr WindowHandle;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string? Tip;

        public uint State;
        public uint StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string? Info;

        public uint Version;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string? InfoTitle;

        public uint InfoFlags;
        public Guid ItemGuid;
        public IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellNotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ExtractIconEx(
        string fileName,
        int iconIndex,
        out IntPtr largeIcon,
        out IntPtr smallIcon,
        uint iconCount);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", EntryPoint = "LoadIconW", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr iconName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, uint item, string? text);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenu(
        IntPtr menu,
        uint flags,
        int x,
        int y,
        int reserved,
        IntPtr window,
        IntPtr rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr menu);
}
