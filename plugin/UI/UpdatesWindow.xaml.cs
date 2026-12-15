using revit_mcp_plugin.Core;
using System;
using System.Windows;

namespace revit_mcp_plugin.UI
{
    public partial class UpdatesWindow : Window
    {
        private readonly UpdateService _updates = UpdateService.Instance;
        private bool _rendering;
        public UpdatesWindow()
        {
            InitializeComponent();
            _updates.Changed += Updates_Changed;
            Closed += (s, e) => _updates.Changed -= Updates_Changed;
            Render();
            if (!_updates.Snapshot.LastChecked.HasValue) _ = _updates.CheckAsync();
        }
        private void Updates_Changed(object sender, EventArgs e) { if (Dispatcher.CheckAccess()) Render(); else Dispatcher.BeginInvoke(new Action(Render)); }
        private void Render()
        {
            _rendering = true;
            var snapshot = _updates.Snapshot;
            CheckedText.Text = snapshot.LastChecked.HasValue ? "Last checked " + snapshot.LastChecked.Value.ToString("HH:mm") : "Not checked yet";
            FeedBanner.Visibility = snapshot.FeedUnavailable ? Visibility.Visible : Visibility.Collapsed;
            RenderRow(snapshot.Server, ServerVersion, ServerStatus, ServerChip, ServerAction);
            RenderRow(snapshot.Plugin, PluginVersion, PluginStatus, PluginChip, PluginAction);
            RenderRow(snapshot.CommandSet, CommandVersion, CommandStatus, CommandChip, CommandAction);
            AutoUpdateCheck.IsChecked = snapshot.AutoUpdate;
            _rendering = false;
        }
        private void RenderRow(UpdateComponent component, System.Windows.Controls.TextBlock version, System.Windows.Controls.TextBlock status, System.Windows.Controls.Border chip, System.Windows.Controls.Button action)
        {
            version.Text = "installed " + (component.InstalledVersion ?? "unknown") + (string.IsNullOrEmpty(component.LatestVersion) ? "" : " · latest " + component.LatestVersion);
            status.Text = Label(component.Status);
            var style = FindResource(ChipStyle(component.Status)) as Style;
            if (style != null) chip.Style = style;
            action.Content = component.Status == UpdateStatus.Unreachable ? "Retry" : "Update now";
            action.IsEnabled = component.Status == UpdateStatus.Available || component.Status == UpdateStatus.Unreachable;
        }
        private static string ChipStyle(UpdateStatus status)
        {
            switch (status)
            {
                case UpdateStatus.UpToDate:
                case UpdateStatus.Staged: return "Plugin.Status.Listening";
                case UpdateStatus.Available: return "Plugin.Status.Warning";
                case UpdateStatus.Unreachable: return "Plugin.Status.Error";
                default: return "Plugin.Status.Stopped";
            }
        }
        private static string Label(UpdateStatus status)
        {
            switch (status)
            {
                case UpdateStatus.UpToDate: return "Up to date ✓";
                case UpdateStatus.Available: return "Update available ▲";
                case UpdateStatus.Downloading: return "Downloading…";
                case UpdateStatus.Staged: return "Staged — restart ▲";
                case UpdateStatus.Unreachable: return "Unreachable ✕";
                case UpdateStatus.NotConfigured: return "Not configured —";
                case UpdateStatus.NotInstalled: return "Not installed —";
                default: return "Checking…";
            }
        }
        private async void CheckAgain_Click(object sender, RoutedEventArgs e) { await _updates.CheckAsync(); }
        private async void ServerAction_Click(object sender, RoutedEventArgs e) { if (_updates.Snapshot.Server.Status == UpdateStatus.Unreachable) await _updates.CheckAsync(); else await _updates.UpdateServerAsync(false); }
        private async void PluginAction_Click(object sender, RoutedEventArgs e) { if (_updates.Snapshot.Plugin.Status == UpdateStatus.Unreachable) await _updates.CheckAsync(); else await _updates.UpdatePluginAsync(false); }
        private async void CommandAction_Click(object sender, RoutedEventArgs e) { if (_updates.Snapshot.CommandSet.Status == UpdateStatus.Unreachable) await _updates.CheckAsync(); else await _updates.UpdateCommandSetAsync(false); }
        private void AutoUpdateCheck_Changed(object sender, RoutedEventArgs e) { if (!_rendering) _updates.SetAutoUpdate(AutoUpdateCheck.IsChecked == true); }
        private void Close_Click(object sender, RoutedEventArgs e) { Close(); }
    }
}
