using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace revit_mcp_plugin.UI
{
    public static class ToastNotifier
    {
        private const double Margin = 16;
        private const double ToastWidth = 420;
        private const double ToastHeight = 48;

        public static void Show(string message, PluginToastKind kind)
        {
            try
            {
                var toast = new PluginToast(message, kind);
                IntPtr owner = Process.GetCurrentProcess().MainWindowHandle;
                _ = new WindowInteropHelper(toast) { Owner = owner };
                PositionToast(toast, owner);
                toast.Show();
            }
            catch
            {
            }
        }

        public static PluginToast ShowSticky(string message, PluginToastKind kind)
        {
            try
            {
                var toast = new PluginToast(message, kind, true);
                IntPtr owner = Process.GetCurrentProcess().MainWindowHandle;
                _ = new WindowInteropHelper(toast) { Owner = owner };
                PositionToast(toast, owner);
                toast.Show();
                return toast;
            }
            catch
            {
                return null;
            }
        }

        private static void PositionToast(PluginToast toast, IntPtr owner)
        {
            if (owner == IntPtr.Zero || !GetWindowRect(owner, out Rect bounds))
                return;

            double scale = GetScale(owner);
            toast.Left = (bounds.Right / scale) - ToastWidth - Margin;
            toast.Top = (bounds.Bottom / scale) - ToastHeight - Margin;
        }

        private static double GetScale(IntPtr owner)
        {
            try
            {
                return GetDpiForWindow(owner) / 96.0;
            }
            catch
            {
                return 1;
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }
    }
}
