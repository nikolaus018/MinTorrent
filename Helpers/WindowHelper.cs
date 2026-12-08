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

    // ---- Minimum window size (WinUI 3 / Windows App SDK 1.6 has no API for it) ----

    private const uint WM_GETMINMAXINFO = 0x0024;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr refData);

    // The delegates must outlive the window, or the GC frees them while Windows still calls them.
    private static readonly List<SubclassProc> KeepAlive = new();

    /// <summary>Stops the window being resized below the given size in effective pixels, at any display scale.</summary>
    public static void SetMinimumSize(Window window, int minWidth, int minHeight)
    {
        var hwnd = GetWindowHandle(window);
        SubclassProc proc = (h, msg, wParam, lParam, id, refData) =>
        {
            if (msg == WM_GETMINMAXINFO)
            {
                uint dpi = GetDpiForWindow(h);
                double scale = dpi == 0 ? 1.0 : dpi / 96.0;
                var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                info.ptMinTrackSize.X = (int)(minWidth * scale);
                info.ptMinTrackSize.Y = (int)(minHeight * scale);
                Marshal.StructureToPtr(info, lParam, false);
            }
            return DefSubclassProc(h, msg, wParam, lParam);
        };
        KeepAlive.Add(proc);
        SetWindowSubclass(hwnd, proc, new IntPtr(1), IntPtr.Zero);
    }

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
