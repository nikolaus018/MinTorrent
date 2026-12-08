using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MinTorrent.Helpers;

/// <summary>
/// Notification-area (system tray) icon for a WinUI window, built on Shell_NotifyIcon since Windows App SDK
/// has no tray API. Left click raises <see cref="LeftClick"/>; right click shows a native menu.
/// Messages arrive through the window's own HWND, which stays alive while the window is hidden.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    public sealed record MenuItem(string Text, Action OnClick, bool Enabled = true)
    {
        public static readonly MenuItem Separator = new("-", () => { });
    }

    private const uint CallbackMessage = 0x8000 + 0x51; // WM_APP + n
    private const uint WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B, WM_NULL = 0x0000;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    private const uint NIIF_INFO = 1, NIIF_RESPECT_QUIET_TIME = 0x80;

    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private readonly uint _taskbarCreated;
    private readonly WindowHelper.MessageHook _hook;
    private string _tip;
    private bool _added;
    private bool _disposed;

    public event EventHandler? LeftClick;
    /// <summary>Builds the right-click menu each time it opens, so items reflect the current state.</summary>
    public Func<IReadOnlyList<MenuItem>>? MenuProvider { get; set; }

    public TrayIcon(IntPtr hwnd, string iconPath, string tooltip)
    {
        _hwnd = hwnd;
        _tip = Truncate(tooltip);
        int size = GetSystemMetrics(49 /* SM_CXSMICON */);
        _icon = LoadImage(IntPtr.Zero, iconPath, 1 /* IMAGE_ICON */, size, size, 0x10 /* LR_LOADFROMFILE */);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        TryEnableDarkMenus();

        _hook = OnMessage;
        WindowHelper.AddMessageHook(hwnd, _hook);
        Add();
    }

    public string Tooltip
    {
        get => _tip;
        set
        {
            var tip = Truncate(value);
            if (tip == _tip) return;
            _tip = tip;
            if (_added)
            {
                var data = NewData(NIF_TIP);
                Shell_NotifyIcon(NIM_MODIFY, ref data);
            }
        }
    }

    /// <summary>A notification balloon / toast from the tray icon (respects Do Not Disturb).</summary>
    public void ShowNotification(string title, string text)
    {
        if (!_added) return;
        var data = NewData(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NIIF_INFO | NIIF_RESPECT_QUIET_TIME;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void Add()
    {
        var data = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private IntPtr? OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_disposed) return null;
        if (msg == _taskbarCreated)
        {
            // Explorer restarted: its tray forgot us.
            Add();
            return null;
        }
        if (msg != CallbackMessage) return null;

        switch ((uint)lParam.ToInt64() & 0xFFFF)
        {
            case WM_LBUTTONUP:
                LeftClick?.Invoke(this, EventArgs.Empty);
                break;
            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                ShowMenu();
                break;
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var items = MenuProvider?.Invoke();
        if (items == null || items.Count == 0) return;

        var menu = CreatePopupMenu();
        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Text == "-") AppendMenu(menu, 0x800 /* MF_SEPARATOR */, UIntPtr.Zero, null);
                else AppendMenu(menu, item.Enabled ? 0u : 1u /* MF_GRAYED */, (UIntPtr)(uint)(i + 1), item.Text);
            }

            GetCursorPos(out var pt);
            // Without this the menu doesn't close when the user clicks elsewhere.
            SetForegroundWindow(_hwnd);
            int chosen = TrackPopupMenuEx(menu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= items.Count) items[chosen - 1].OnClick();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private NOTIFYICONDATA NewData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    private static string Truncate(string s) => s.Length > 127 ? s[..127] : s;

    // Native menus follow the dark theme only if the process opts in (uxtheme ordinals; harmless if missing).
    private static void TryEnableDarkMenus()
    {
        try
        {
            SetPreferredAppMode(1 /* AllowDark */);
            FlushMenuThemes();
        }
        catch
        {
            // Older Windows: light menus.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            var data = NewData(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        WindowHelper.RemoveMessageHook(_hwnd, _hook);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();
}
