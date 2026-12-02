using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace revit_mcp_plugin.UI
{
    public enum PluginToastKind
    {
        Info,
        Success,
        Warning,
        Error
    }

    public partial class PluginToast : Window
    {
        private readonly DispatcherTimer dismissTimer;

        public PluginToast(string message, PluginToastKind kind, bool sticky = false)
        {
            InitializeComponent();
            MessageTextBlock.Text = message ?? string.Empty;
            AccentBorder.Background = FindResource(GetAccentBrushKey(kind)) as Brush;

            Closed += PluginToast_Closed;

            if (sticky)
                return;

            dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(4500) };
            dismissTimer.Tick += DismissTimer_Tick;
            ContentRendered += PluginToast_ContentRendered;
        }

        private static string GetAccentBrushKey(PluginToastKind kind)
        {
            switch (kind)
            {
                case PluginToastKind.Warning:
                    return "Plugin.Brush.Status.Warning";
                case PluginToastKind.Error:
                    return "Plugin.Brush.Status.Critical";
                default:
                    return "Plugin.Brush.Status.Connected";
            }
        }

        private void DismissTimer_Tick(object sender, EventArgs e)
        {
            Close();
        }

        private void PluginToast_ContentRendered(object sender, EventArgs e)
        {
            dismissTimer.Start();
        }

        private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Close();
        }

        private void PluginToast_Closed(object sender, EventArgs e)
        {
            if (dismissTimer != null)
            {
                dismissTimer.Stop();
                dismissTimer.Tick -= DismissTimer_Tick;
            }
            ContentRendered -= PluginToast_ContentRendered;
            Closed -= PluginToast_Closed;
        }
    }
}
