using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WallLift.Services;

/// <summary>
/// Optional test-only placement. Set WALLLIFT_TEST_SCREEN=2 to open the main
/// window on the first non-primary monitor. Normal launches keep the saved
/// position and are not forced onto a secondary display.
/// </summary>
public static class WindowPlacement
{
    private const int MdtEffectiveDpi = 0;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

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

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    private const uint MonitorDefaultToNearest = 2;

    /// <summary>
    /// Work area of the monitor that hosts the window, converted to DIP.
    /// Falls back to the primary work area when the handle is not ready.
    /// </summary>
    public static System.Windows.Rect GetWorkAreaDip(IntPtr hwnd)
    {
        try
        {
            if (hwnd != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                    if (GetMonitorInfo(monitor, ref info) &&
                        info.Work.Right > info.Work.Left && info.Work.Bottom > info.Work.Top)
                    {
                        var scale = GetScale(monitor);
                        if (scale <= 0) scale = 1;
                        return new System.Windows.Rect(
                            info.Work.Left / scale,
                            info.Work.Top / scale,
                            (info.Work.Right - info.Work.Left) / scale,
                            (info.Work.Bottom - info.Work.Top) / scale);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error("Failed to read the monitor work area", ex);
        }

        return SystemParameters.WorkArea;
    }

    /// <summary>
    /// Pure geometry for <see cref="FitToWorkArea"/>: shrink a design size so
    /// it fits the work area with a margin (VIS-16). Never returns a size
    /// larger than the design, and never negative.
    /// </summary>
    internal static (double Width, double Height) FitSize(
        double workWidth, double workHeight, double designWidth, double designHeight, double margin)
    {
        var width = Math.Max(0, Math.Min(designWidth, workWidth - margin));
        var height = Math.Max(0, Math.Min(designHeight, workHeight - margin));
        return (width, height);
    }

    /// <summary>
    /// Shrink a (usually fixed-size) window so it fits the work area of the
    /// monitor hosting it. Call after the handle exists, e.g. on
    /// <c>SourceInitialized</c> or <c>Loaded</c>.
    /// </summary>
    public static void FitToWorkArea(Window window, double margin = 12)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var work = GetWorkAreaDip(handle);
            if (work.Width <= 0 || work.Height <= 0) return;

            var designWidth = double.IsNaN(window.Width) ? 0 : window.Width;
            var designHeight = double.IsNaN(window.Height) ? 0 : window.Height;
            if (designWidth <= 0 || designHeight <= 0) return;

            var (width, height) = FitSize(work.Width, work.Height, designWidth, designHeight, margin);
            if (width <= 0 || height <= 0) return;

            // Relax the minimum first, otherwise WPF keeps the old minimum.
            if (window.MinWidth > width) window.MinWidth = width;
            if (window.MinHeight > height) window.MinHeight = height;
            window.Width = width;
            window.Height = height;
        }
        catch (Exception ex)
        {
            LogService.Error($"Failed to fit window {window.GetType().Name} to the work area", ex);
        }
    }

    public static void ApplyTestScreenIfRequested(Window window)
    {
        var setting = Environment.GetEnvironmentVariable("WALLLIFT_TEST_SCREEN");
        if (setting is not ("2" or "secondary" or "Secondary")) return;

        window.SourceInitialized += (_, _) =>
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero) return;

                var monitors = EnumerateMonitors();
                if (monitors.Count < 2) return;
                var primary = monitors.FirstOrDefault(x => (x.Info.Flags & 1) != 0);
                var target = monitors.FirstOrDefault(x => x.Info.Flags == 0);
                if (target.Info.Work.Right <= target.Info.Work.Left) return;

                var scale = GetScale(target.Monitor);
                var width = (int)Math.Round((double.IsNaN(window.Width) ? 920 : window.Width) * scale);
                var height = (int)Math.Round((double.IsNaN(window.Height) ? 580 : window.Height) * scale);
                var x = target.Info.Work.Left + (int)Math.Round(32 * scale);
                var y = target.Info.Work.Top + (int)Math.Round(32 * scale);

                var maxX = target.Info.Work.Right - width;
                var maxY = target.Info.Work.Bottom - height;
                x = Math.Clamp(x, target.Info.Work.Left, Math.Max(target.Info.Work.Left, maxX));
                y = Math.Clamp(y, target.Info.Work.Top, Math.Max(target.Info.Work.Top, maxY));

                SetWindowPos(handle, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate);
                _ = primary;
            }
            catch (Exception ex)
            {
                LogService.Error("Failed to place the test window on the secondary screen", ex);
            }
        };
    }

    private static List<(IntPtr Monitor, MonitorInfo Info)> EnumerateMonitors()
    {
        var result = new List<(IntPtr, MonitorInfo)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
                result.Add((monitor, info));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static double GetScale(IntPtr monitor)
    {
        try
        {
            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
                return dpiX / 96.0;
        }
        catch { }
        return 1.0;
    }
}
