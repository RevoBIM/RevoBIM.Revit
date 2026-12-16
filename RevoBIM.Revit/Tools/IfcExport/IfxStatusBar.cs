using System;
using System.Runtime.InteropServices;

namespace RevoBIM.Tools.IfcExport
{
    internal static class IfxNative
    {
        internal delegate IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        internal const int GwlpWndProc = -4;
        internal const uint WmSetText = 0x000C;
        internal const uint SbSetTextA = 0x0401;
        internal const uint SbSetTextW = 0x040B;

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowExW")]
        internal static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        internal static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

        [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
        internal static extern IntPtr CallWindowProc(IntPtr previous, IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        /// <summary>To the taskbar, without taking the focus from what the user is doing.</summary>
        internal static void Minimise(IntPtr window)
        {
            const int showMinNoActive = 7;
            try { if (window != IntPtr.Zero) ShowWindow(window, showMinNoActive); }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// Listens to what is written to this Revit's status bar. The IFC exporter has no progress event, but it puts the element it
    /// is on there, from the thread that is busy exporting - so listening on that thread is the one way to see it move, and the
    /// last line written names the element an export stuck on.
    /// </summary>
    internal sealed class IfxStatusBar : IDisposable
    {
        private readonly IntPtr bar;
        private readonly IntPtr previous;
        private readonly Action<string> heard;
        // Held for as long as Windows may call it.
        private readonly IfxNative.WindowProc listen;

        internal IfxStatusBar(IntPtr mainWindow, Action<string> heard, Action<string> log)
        {
            this.heard = heard;
            try
            {
                bar = IfxNative.FindWindowEx(mainWindow, IntPtr.Zero, "msctls_statusbar32", null);
                if (bar == IntPtr.Zero)
                {
                    log("no status bar found: the export runs, but without element progress");
                    return;
                }
                listen = Listen;
                previous = IfxNative.SetWindowLongPtr(bar, IfxNative.GwlpWndProc, Marshal.GetFunctionPointerForDelegate(listen));
                log(previous != IntPtr.Zero ? "listening to the status bar" : "the status bar could not be listened to");
            }
            catch (Exception error) { log("the status bar could not be listened to: " + error.Message); }
        }

        private IntPtr Listen(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                // With the owner-drawn flag the pointer is the owner's own data, not text.
                bool ownerDrawn = (wParam.ToInt64() & 0x1000) != 0;
                if (lParam != IntPtr.Zero)
                {
                    if (message == IfxNative.WmSetText || (message == IfxNative.SbSetTextW && !ownerDrawn))
                        heard(Marshal.PtrToStringUni(lParam));
                    else if (message == IfxNative.SbSetTextA && !ownerDrawn)
                        heard(Marshal.PtrToStringAnsi(lParam));
                }
            }
            catch (Exception) { /* an exception must not cross back into Windows */ }
            return IfxNative.CallWindowProc(previous, window, message, wParam, lParam);
        }

        public void Dispose()
        {
            try
            {
                if (previous != IntPtr.Zero) IfxNative.SetWindowLongPtr(bar, IfxNative.GwlpWndProc, previous);
            }
            catch (Exception) { }
            GC.KeepAlive(listen);
        }
    }
}
