using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace CatchCapture.Utilities
{
    /// <summary>
    /// Helpers for converting between physical screen pixels (GDI/Win32/UIA) and
    /// WPF device-independent pixels (DIPs) across multi-monitor and Per-Monitor DPI setups.
    /// </summary>
    public static class DisplayCoordinateHelper
    {
        private const int WM_GETMINMAXINFO = 0x0024;
        private const int WM_DPICHANGED = 0x02E0;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOOWNERZORDER = 0x0200;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct NATIVE_POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public NATIVE_POINT ptReserved;
            public NATIVE_POINT ptMaxSize;
            public NATIVE_POINT ptMaxPosition;
            public NATIVE_POINT ptMinTrackSize;
            public NATIVE_POINT ptMaxTrackSize;
        }
        /// <summary>
        /// Gets the physical virtual screen bounds across all monitors.
        /// </summary>
        public static System.Drawing.Rectangle GetPhysicalVirtualScreen()
        {
            return System.Windows.Forms.SystemInformation.VirtualScreen;
        }

        /// <summary>
        /// Converts a physical screen rectangle to pixel coordinates relative to a full-virtual-screen capture bitmap.
        /// </summary>
        public static Int32Rect PhysicalRectToBitmapRect(Int32Rect physicalScreenRect, int bitmapPixelWidth, int bitmapPixelHeight)
        {
            var vBounds = GetPhysicalVirtualScreen();
            int relX = physicalScreenRect.X - vBounds.X;
            int relY = physicalScreenRect.Y - vBounds.Y;
            int w = physicalScreenRect.Width;
            int h = physicalScreenRect.Height;

            if (relX < 0) { w += relX; relX = 0; }
            if (relY < 0) { h += relY; relY = 0; }
            if (relX >= bitmapPixelWidth) relX = Math.Max(0, bitmapPixelWidth - 1);
            if (relY >= bitmapPixelHeight) relY = Math.Max(0, bitmapPixelHeight - 1);
            if (relX + w > bitmapPixelWidth) w = Math.Max(0, bitmapPixelWidth - relX);
            if (relY + h > bitmapPixelHeight) h = Math.Max(0, bitmapPixelHeight - relY);

            return new Int32Rect(relX, relY, w, h);
        }

        /// <summary>
        /// Converts a WPF Window-local DIP rectangle to physical pixel coordinates relative to a full-virtual-screen capture bitmap.
        /// </summary>
        public static Int32Rect DipRectToBitmapRect(Visual visual, Rect dipRect, int bitmapPixelWidth, int bitmapPixelHeight)
        {
            Point topLeftPx = visual.PointToScreen(dipRect.TopLeft);
            Point bottomRightPx = visual.PointToScreen(dipRect.BottomRight);
            var physicalRect = new Int32Rect(
                (int)Math.Round(topLeftPx.X),
                (int)Math.Round(topLeftPx.Y),
                (int)Math.Round(bottomRightPx.X - topLeftPx.X),
                (int)Math.Round(bottomRightPx.Y - topLeftPx.Y));

            return PhysicalRectToBitmapRect(physicalRect, bitmapPixelWidth, bitmapPixelHeight);
        }

        /// <summary>
        /// Gets the WPF DIP working area for the monitor containing the given WPF window (or primary monitor fallback).
        /// </summary>
        public static Rect GetMonitorWorkAreaDip(Window window)
        {
            try
            {
                double centerDipX = window.Left + Math.Max(0, window.ActualWidth > 0 ? window.ActualWidth : window.Width) / 2.0;
                double centerDipY = window.Top + Math.Max(0, window.ActualHeight > 0 ? window.ActualHeight : window.Height) / 2.0;

                var dpi = VisualTreeHelper.GetDpi(window);
                var ptPx = new System.Drawing.Point(
                    (int)Math.Round(centerDipX * dpi.DpiScaleX),
                    (int)Math.Round(centerDipY * dpi.DpiScaleY));

                var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                var screen = hwnd != IntPtr.Zero
                    ? System.Windows.Forms.Screen.FromHandle(hwnd)
                    : System.Windows.Forms.Screen.FromPoint(ptPx);

                var wa = screen.WorkingArea;
                if (PresentationSource.FromVisual(window)?.CompositionTarget != null)
                {
                    var fromDevice = PresentationSource.FromVisual(window)!.CompositionTarget.TransformFromDevice;
                    Point tl = fromDevice.Transform(new Point(wa.Left, wa.Top));
                    Point br = fromDevice.Transform(new Point(wa.Right, wa.Bottom));
                    return new Rect(tl, br);
                }

                return new Rect(
                    wa.Left / dpi.DpiScaleX,
                    wa.Top / dpi.DpiScaleY,
                    wa.Width / dpi.DpiScaleX,
                    wa.Height / dpi.DpiScaleY);
            }
            catch
            {
                return SystemParameters.WorkArea;
            }
        }

        /// <summary>
        /// Gets the WPF DIP working area for the monitor containing the specified physical screen point.
        /// </summary>
        public static Rect GetMonitorWorkAreaDipFromScreenPoint(Visual? referenceVisual, int physicalX, int physicalY)
        {
            try
            {
                var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(physicalX, physicalY));
                var wa = screen.WorkingArea;

                if (referenceVisual != null)
                {
                    var source = PresentationSource.FromVisual(referenceVisual);
                    if (source?.CompositionTarget != null)
                    {
                        var fromDevice = source.CompositionTarget.TransformFromDevice;
                        Point tl = fromDevice.Transform(new Point(wa.Left, wa.Top));
                        Point br = fromDevice.Transform(new Point(wa.Right, wa.Bottom));
                        return new Rect(tl, br);
                    }
                }

                return new Rect(wa.Left, wa.Top, wa.Width, wa.Height);
            }
            catch
            {
                return SystemParameters.WorkArea;
            }
        }

        /// <summary>
        /// Clamps a window's size, MinWidth/MinHeight, and position so it fits comfortably
        /// within the active monitor's working area on small/high-DPI laptop screens.
        /// </summary>
        public static void FitWindowToMonitorWorkArea(
            Window window,
            double maxWidthRatio = 0.94,
            double maxHeightRatio = 0.94,
            bool clampPosition = true)
        {
            if (window == null) return;

            void ApplyFit()
            {
                try
                {
                    if (window.WindowState == WindowState.Maximized) return;

                    var hwnd = new WindowInteropHelper(window).Handle;
                    Rect wa = hwnd != IntPtr.Zero
                        ? GetMonitorWorkAreaDip(window)
                        : GetMonitorWorkAreaDipFromScreenPoint(
                            null,
                            System.Windows.Forms.Cursor.Position.X,
                            System.Windows.Forms.Cursor.Position.Y);

                    if (wa.Width <= 0 || wa.Height <= 0) return;

                    double maxW = Math.Max(320, Math.Floor(wa.Width * maxWidthRatio));
                    double maxH = Math.Max(280, Math.Floor(wa.Height * maxHeightRatio));

                    if (window.MinWidth > maxW) window.MinWidth = maxW;
                    if (window.MinHeight > maxH) window.MinHeight = maxH;

                    if (!double.IsNaN(window.Width) && window.Width > maxW) window.Width = maxW;
                    if (!double.IsNaN(window.Height) && window.Height > maxH) window.Height = maxH;

                    if (clampPosition)
                    {
                        double w = !double.IsNaN(window.Width) ? window.Width : (window.ActualWidth > 0 ? window.ActualWidth : maxW);
                        double h = !double.IsNaN(window.Height) ? window.Height : (window.ActualHeight > 0 ? window.ActualHeight : maxH);

                        if (double.IsNaN(window.Left) || window.Left < wa.Left || window.Left + w > wa.Right)
                        {
                            window.Left = wa.Left + Math.Max(0, (wa.Width - w) / 2.0);
                        }
                        if (double.IsNaN(window.Top) || window.Top < wa.Top || window.Top + h > wa.Bottom)
                        {
                            window.Top = wa.Top + Math.Max(0, (wa.Height - h) / 2.0);
                        }
                    }
                }
                catch { }
            }

            ApplyFit();

            if (new WindowInteropHelper(window).Handle == IntPtr.Zero)
            {
                void OnSourceInit(object? s, EventArgs e)
                {
                    window.SourceInitialized -= OnSourceInit;
                    ApplyFit();
                }
                window.SourceInitialized += OnSourceInit;
            }
        }

        /// <summary>
        /// Pins an overlay window to the exact physical VirtualScreen bounds across all monitors
        /// and prevents mixed-DPI WM_DPICHANGED resizing glitches.
        /// </summary>
        public static void InstallVirtualScreenSpan(Window window, Action<Rect>? onDipBoundsUpdated = null)
        {
            if (window == null) return;

            window.WindowState = WindowState.Normal;
            window.WindowStartupLocation = WindowStartupLocation.Manual;

            HwndSourceHook? hook = null;
            HwndSource? attachedSource = null;

            void ApplySpan(HwndSource source)
            {
                var pxBounds = GetPhysicalVirtualScreen();
                if (window.AllowsTransparency && source.CompositionTarget != null)
                {
                    source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                }

                SetWindowPos(
                    source.Handle,
                    IntPtr.Zero,
                    pxBounds.X,
                    pxBounds.Y,
                    pxBounds.Width,
                    pxBounds.Height,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);

                Rect dipBounds;
                if (source.CompositionTarget != null)
                {
                    var m = source.CompositionTarget.TransformFromDevice;
                    Point tl = m.Transform(new Point(pxBounds.X, pxBounds.Y));
                    Point br = m.Transform(new Point(pxBounds.Right, pxBounds.Bottom));
                    dipBounds = new Rect(tl, br);
                }
                else
                {
                    dipBounds = new Rect(pxBounds.X, pxBounds.Y, pxBounds.Width, pxBounds.Height);
                }

                onDipBoundsUpdated?.Invoke(dipBounds);
            }

            void AttachAndApply(HwndSource source)
            {
                if (attachedSource != null) return;
                attachedSource = source;
                hook = (IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg == WM_DPICHANGED)
                    {
                        handled = true;
                        return IntPtr.Zero;
                    }
                    if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
                    {
                        var pxBounds = GetPhysicalVirtualScreen();
                        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                        mmi.ptMaxSize.x = Math.Max(mmi.ptMaxSize.x, pxBounds.Width + 64);
                        mmi.ptMaxSize.y = Math.Max(mmi.ptMaxSize.y, pxBounds.Height + 64);
                        mmi.ptMaxTrackSize.x = Math.Max(mmi.ptMaxTrackSize.x, pxBounds.Width + 64);
                        mmi.ptMaxTrackSize.y = Math.Max(mmi.ptMaxTrackSize.y, pxBounds.Height + 64);
                        Marshal.StructureToPtr(mmi, lParam, true);
                    }
                    return IntPtr.Zero;
                };
                attachedSource.AddHook(hook);
                ApplySpan(attachedSource);
            }

            void OnSourceInitialized(object? s, EventArgs e)
            {
                window.SourceInitialized -= OnSourceInitialized;
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                var src = HwndSource.FromHwnd(hwnd);
                if (src != null) AttachAndApply(src);
            }

            void OnClosed(object? s, EventArgs e)
            {
                window.SourceInitialized -= OnSourceInitialized;
                window.Closed -= OnClosed;
                if (attachedSource != null && hook != null)
                {
                    try { attachedSource.RemoveHook(hook); } catch { }
                    hook = null;
                    attachedSource = null;
                }
            }

            window.Closed += OnClosed;

            var existingHwnd = new WindowInteropHelper(window).Handle;
            if (existingHwnd != IntPtr.Zero)
            {
                var src = HwndSource.FromHwnd(existingHwnd);
                if (src != null)
                {
                    AttachAndApply(src);
                    return;
                }
            }

            window.SourceInitialized += OnSourceInitialized;
        }
    }
}
