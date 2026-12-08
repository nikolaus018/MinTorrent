using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace MinTorrent.Helpers;

public static class WindowHelper
{
    public static IntPtr GetWindowHandle(Window window)
    {
        return WindowNative.GetWindowHandle(window);
    }

    public static AppWindow GetAppWindow(Window window)
    {
        var hwnd = GetWindowHandle(window);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(windowId);
    }

    public static void InitializePickerWithWindow(object picker, Window window)
    {
        var hwnd = GetWindowHandle(window);
        InitializeWithWindow.Initialize(picker, hwnd);
    }

    /// <summary>Display scale of the window (1.0 at 100 %, 1.5 at 150 %).</summary>
    public static double GetScale(Window window)
    {
        uint dpi = GetDpiForWindow(GetWindowHandle(window));
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    // ---- Window messages (WinUI 3 doesn't expose WndProc) ----

    /// <summary>Returns a result to swallow the message, or null to let the window handle it.</summary>
    public delegate IntPtr? MessageHook(uint msg, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr refData);

    private static readonly Dictionary<IntPtr, List<MessageHook>> Hooks = new();
    // The delegate must outlive the window, or the GC frees it while Windows still calls it.
    private static readonly SubclassProc Proc = WndProc;

    public static void AddMessageHook(IntPtr hwnd, MessageHook hook)
    {
        if (!Hooks.TryGetValue(hwnd, out var list))
        {
            Hooks[hwnd] = list = new List<MessageHook>();
            SetWindowSubclass(hwnd, Proc, new IntPtr(1), IntPtr.Zero);
        }
        list.Add(hook);
    }

    public static void RemoveMessageHook(IntPtr hwnd, MessageHook hook)
    {
        if (Hooks.TryGetValue(hwnd, out var list)) list.Remove(hook);
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr refData)
    {
        if (Hooks.TryGetValue(hwnd, out var list))
        {
            foreach (var hook in list.ToArray())
            {
                try
                {
                    if (hook(msg, wParam, lParam) is { } result) return result;
                }
                catch (Exception ex)
                {
                    App.LogCrash(ex); // an exception escaping a WndProc kills the process
                }
            }
        }
        return DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    private const uint WM_GETMINMAXINFO = 0x0024;

    /// <summary>Stops the window being resized below the given size in effective pixels, at any display scale.</summary>
    public static void SetMinimumSize(Window window, int minWidth, int minHeight)
    {
        AddMessageHook(GetWindowHandle(window), (msg, wParam, lParam) =>
        {
            if (msg != WM_GETMINMAXINFO) return null;
            uint dpi = GetDpiForWindow(GetWindowHandle(window));
            double scale = dpi == 0 ? 1.0 : dpi / 96.0;
            var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            info.ptMinTrackSize.X = (int)(minWidth * scale);
            info.ptMinTrackSize.Y = (int)(minHeight * scale);
            Marshal.StructureToPtr(info, lParam, false);
            return IntPtr.Zero;
        });
    }

    /// <summary>Brings the window to the foreground even when another app has focus (tray click, link from a browser).</summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        var foreground = GetForegroundWindow();
        uint fgThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
        uint ourThread = GetCurrentThreadId();
        // Windows only lets the foreground thread hand over focus; borrowing its input queue for a moment counts.
        bool attached = fgThread != 0 && fgThread != ourThread && AttachThreadInput(ourThread, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(ourThread, fgThread, false);
        }
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr processId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, IntPtr id, IntPtr refData);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
