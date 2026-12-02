using System.Windows;
using System.Windows.Controls;
using revit_mcp_plugin.Core;

namespace revit_mcp_plugin.UI
{
    /// <summary>
    /// Interaction logic for SettingsWindow.xaml
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private CommandSetSettingsPage commandSetPage;
        private bool isInitialized = false;

        public SettingsWindow(string revitYear)
        {
            InitializeComponent();

            SocketService.Instance.StatusChanged += SocketService_StatusChanged;
            Closed += SettingsWindow_Closed;

            try
            {
                RenderStatus(SocketService.Instance.Status);

                // Initialize pages
                commandSetPage = new CommandSetSettingsPage(revitYear);

                // Load the default page
                ContentFrame.Navigate(commandSetPage);

                isInitialized = true;
            }
            catch
            {
                SocketService.Instance.StatusChanged -= SocketService_StatusChanged;
                Closed -= SettingsWindow_Closed;
                throw;
            }
        }

        private void SocketService_StatusChanged(object sender, ServiceStatus status)
        {
            if (Dispatcher.CheckAccess())
            {
                RenderStatus(status);
                return;
            }

            Dispatcher.BeginInvoke(new System.Action(() => RenderStatus(status)));
        }

        private void RenderStatus(ServiceStatus status)
        {
            ServiceStatusText.Text = GetStateLabel(status.State);
            ServiceStatusPort.Text = $"Port {status.Port}";
            ServiceStatusDetails.Text = status.Message;
            EffectiveSettingsText.Text = $"Effective port: {status.Port} · failure handling: {FailureGuard.Mode.ToString().ToLowerInvariant()} · source: command registry";

            if (status.State == ServiceState.ClientConnected || status.State == ServiceState.CommandRunning)
                ServiceStatusDetails.Text += $"  {status.ClientCount} client(s).";

            if (!string.IsNullOrEmpty(status.ActiveCommand))
                ServiceStatusDetails.Text += $"  Active command: {status.ActiveCommand}.";

            string styleKey = status.State == ServiceState.Error ? "Plugin.Status.Error" :
                status.State == ServiceState.Starting ? "Plugin.Status.Warning" :
                status.State == ServiceState.Listening || status.State == ServiceState.ClientConnected || status.State == ServiceState.CommandRunning ? "Plugin.Status.Listening" :
                "Plugin.Status.Stopped";
            var style = ResolveStyle(styleKey);
            if (style != null) ServiceStatusBorder.Style = style;
        }

        private Style ResolveStyle(string key)
        {
            try
            {
                return FindResource(key) as Style;
            }
            catch (ResourceReferenceKeyNotFoundException)
            {
                return null;
            }
        }

        private static string GetStateLabel(ServiceState state)
        {
            switch (state)
            {
                case ServiceState.Starting: return "Starting";
                case ServiceState.Listening: return "Listening";
                case ServiceState.ClientConnected: return "Client connected";
                case ServiceState.CommandRunning: return "Command running";
                case ServiceState.Error: return "Unavailable";
                default: return "Stopped";
            }
        }

        private void SettingsWindow_Closed(object sender, System.EventArgs e)
        {
            SocketService.Instance.StatusChanged -= SocketService_StatusChanged;
        }

        private void NavListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!isInitialized) return;

            if (NavListBox.SelectedItem == CommandSetItem)
            {
                ContentFrame.Navigate(commandSetPage);
            }
        }
    }
}
