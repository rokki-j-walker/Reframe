using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WallLift.Services;

/// <summary>
/// Makes a borderless WindowChrome window maximize to the monitor work area
/// instead of the full monitor (which would cover the taskbar).
/// </summary>
public static class WindowChromeHelper
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmSysCommand = 0x0112;
    private const int WmNcLButtonDoubleClick = 0x00A3;
    private const int ScSize = 0xF000;
    private const int ScMaximize = 0xF030;
    private const int MonitorDefaultToNearest = 2;
    private const int GwlStyle = -16;
    private const long WsThickFrame = 0x00040000L;
    private const long WsMaximizeBox = 0x00010000L;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int index)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, index) : new IntPtr(GetWindowLong32(hWnd, index));

    private static void SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value)
    {
        if (IntPtr.Size == 8) SetWindowLongPtr64(hWnd, index, value);
        else SetWindowLong32(hWnd, index, value.ToInt32());
    }

    public static void Attach(Window window, bool fixedSize = false, bool lockMaxSize = true)
    {
        window.SourceInitialized += (_, _) =>
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (fixedSize) ApplyFixedSizeFlags(handle);
                HwndSource.FromHwnd(handle)?.AddHook(
                    (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                        Hook(hwnd, msg, wParam, lParam, ref handled, fixedSize, lockMaxSize, window));
            }
            catch (Exception ex)
            {
                LogService.Error("Failed to attach the window chrome hook", ex);
            }
        };
    }

    private static void ApplyFixedSizeFlags(IntPtr hwnd)
    {
        var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        style &= ~(WsThickFrame | WsMaximizeBox);
        SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(style));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    public static void SetFixedSize(Window window, bool fixedSize)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var style = GetWindowLongPtr(handle, GwlStyle).ToInt64();
            if (fixedSize)
                style &= ~(WsThickFrame | WsMaximizeBox);
            else
                style |= (WsThickFrame | WsMaximizeBox);
            SetWindowLongPtr(handle, GwlStyle, new IntPtr(style));
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
                SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to toggle fixed-size window flags", ex);
        }
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled,
        bool fixedSize, bool lockMaxSize, Window window)
    {
        if (fixedSize && msg == WmSysCommand)
        {
            var command = wParam.ToInt32() & 0xFFF0;
            if (command is ScSize or ScMaximize)
            {
                handled = true;
                return IntPtr.Zero;
            }
        }

        if (fixedSize && msg == WmNcLButtonDoubleClick)
        {
            handled = true;
            return IntPtr.Zero;
        }

        if (msg != WmGetMinMaxInfo) return IntPtr.Zero;

        try
        {
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero) return IntPtr.Zero;

            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;

            var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);

            if (fixedSize && lockMaxSize && window.IsLoaded && window.ActualWidth > 0 && window.ActualHeight > 0)
            {
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                var width = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
                var height = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);
                var rect = new Rect();
                GetWindowRect(hwnd, out rect);

                mmi.MaxSize.X = width;
                mmi.MaxSize.Y = height;
                mmi.MaxTrackSize.X = width;
                mmi.MaxTrackSize.Y = height;
                mmi.MaxPosition.X = rect.Left - info.Monitor.Left;
                mmi.MaxPosition.Y = rect.Top - info.Monitor.Top;
                Marshal.StructureToPtr(mmi, lParam, false);
                handled = true;
                return IntPtr.Zero;
            }

            mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left;
            mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
            mmi.MaxSize.X = info.Work.Right - info.Work.Left;
            mmi.MaxSize.Y = info.Work.Bottom - info.Work.Top;
            mmi.MaxTrackSize.X = mmi.MaxSize.X;
            mmi.MaxTrackSize.Y = mmi.MaxSize.Y;
            Marshal.StructureToPtr(mmi, lParam, false);
            handled = true;
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to calculate maximized window bounds", ex);
        }

        return IntPtr.Zero;
    }
}
