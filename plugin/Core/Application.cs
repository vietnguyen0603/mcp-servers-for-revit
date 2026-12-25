using System;
using Autodesk.Revit.UI;
using System.Reflection;
using System.Windows.Media.Imaging;
using revit_mcp_plugin.Configuration;



namespace revit_mcp_plugin.Core
{
    public class Application : IExternalApplication
    {
        private static PushButton _serviceToggle;

        public Result OnStartup(UIControlledApplication application)
        {
            ConfigurationManager configManager = new ConfigurationManager(new Utils.Logger());
            configManager.LoadConfiguration();
            int port = configManager.Config?.Settings?.Port ?? 8080;

            RibbonPanel mcpPanel = application.CreateRibbonPanel("Revit MCP Plugin");

            PushButtonData pushButtonData = new PushButtonData("ID_EXCMD_TOGGLE_REVIT_MCP", "Start MCP\r\nServer",
                Assembly.GetExecutingAssembly().Location, "revit_mcp_plugin.Core.MCPServiceConnection");
            pushButtonData.ToolTip = $"Start MCP Server on port {port}.";
            // Enabled on the start page too, so open_document can open the first model.
            pushButtonData.AvailabilityClassName = typeof(AlwaysAvailable).FullName;
            pushButtonData.Image = new BitmapImage(new Uri("/RevitMCPPlugin;component/Core/Ressources/icon-16.png", UriKind.RelativeOrAbsolute));
            pushButtonData.LargeImage = new BitmapImage(new Uri("/RevitMCPPlugin;component/Core/Ressources/icon-32.png", UriKind.RelativeOrAbsolute));
            _serviceToggle = mcpPanel.AddItem(pushButtonData) as PushButton;

            PushButtonData mcp_settings_pushButtonData = new PushButtonData("ID_EXCMD_MCP_SETTINGS", "Settings",
                Assembly.GetExecutingAssembly().Location, "revit_mcp_plugin.Core.Settings");
            mcp_settings_pushButtonData.ToolTip = "MCP Settings";
            mcp_settings_pushButtonData.AvailabilityClassName = typeof(AlwaysAvailable).FullName;
            mcp_settings_pushButtonData.Image = new BitmapImage(new Uri("/RevitMCPPlugin;component/Core/Ressources/settings-16.png", UriKind.RelativeOrAbsolute));
            mcp_settings_pushButtonData.LargeImage = new BitmapImage(new Uri("/RevitMCPPlugin;component/Core/Ressources/settings-32.png", UriKind.RelativeOrAbsolute));
            mcpPanel.AddItem(mcp_settings_pushButtonData);

            // Answer transaction warnings / errors raised by MCP commands instead of
            // letting a modal failure dialog block Revit (active only while a command runs).
            FailureGuard.Register(application.ControlledApplication, new Utils.Logger());
            application.ControlledApplication.DocumentOpened += RefreshSession;
            application.ControlledApplication.DocumentCreated += RefreshSession;
            application.ControlledApplication.DocumentClosing += RefreshSession;
            application.ControlledApplication.DocumentClosed += RefreshSession;
            application.ControlledApplication.DocumentSaved += RefreshSession;
            application.ControlledApplication.DocumentSavedAs += RefreshSession;
            application.ViewActivated += RefreshSession;
            try { UpdateService.Instance.Start(application.ControlledApplication.VersionNumber); } catch { }

            return Result.Succeeded;
        }

        internal static void UpdateServiceToggle(bool isRunning, int port)
        {
            if (_serviceToggle == null)
                return;

            _serviceToggle.ItemText = isRunning ? "Stop MCP\r\nServer" : "Start MCP\r\nServer";
            _serviceToggle.ToolTip = isRunning
                ? $"Stop MCP Server listening on 0.0.0.0:{port}."
                : $"Start MCP Server on port {port}.";
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            application.ControlledApplication.DocumentOpened -= RefreshSession;
            application.ControlledApplication.DocumentCreated -= RefreshSession;
            application.ControlledApplication.DocumentClosing -= RefreshSession;
            application.ControlledApplication.DocumentClosed -= RefreshSession;
            application.ControlledApplication.DocumentSaved -= RefreshSession;
            application.ControlledApplication.DocumentSavedAs -= RefreshSession;
            application.ViewActivated -= RefreshSession;
            try
            {
                SocketService.Instance.Stop();
            }
            catch { }

            FailureGuard.Unregister();
            try { UpdateService.Instance.SchedulePluginInstallOnShutdown(); } catch { }

            return Result.Succeeded;
        }

        private static void RefreshSession(object sender, EventArgs args)
        {
            SocketService.Instance.RefreshSession();
        }
    }
}
