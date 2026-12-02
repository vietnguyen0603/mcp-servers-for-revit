using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using revit_mcp_plugin.UI;
using System;

namespace revit_mcp_plugin.Core
{
    [Transaction(TransactionMode.Manual)]
    public class MCPServiceConnection : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            PluginToast sticky = null;
            try
            {
                // Obtain socket service.
                SocketService service = SocketService.Instance;

                if (service.IsRunning)
                {
                    service.Stop();
                    Application.UpdateServiceToggle(false, service.Port);
                    ToastNotifier.Show("MCP server stopped", PluginToastKind.Info);
                }
                else
                {
                    sticky = ToastNotifier.ShowSticky("Starting MCP server…", PluginToastKind.Info);
                    service.Initialize(commandData.Application);
                    Application.UpdateServiceToggle(false, service.Port);
                    SocketStartResult result = service.Start();
                    CloseToast(sticky);
                    sticky = null;
                    if (result.Succeeded)
                    {
                        Application.UpdateServiceToggle(true, service.Port);
                        ToastNotifier.Show($"MCP server started · port {service.Port}", PluginToastKind.Success);
                    }
                    else
                    {
                        ToastNotifier.Show(result.ErrorMessage, PluginToastKind.Error);
                    }
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                CloseToast(sticky);
                SocketService.Instance.ReportError(ex.Message);
                ToastNotifier.Show($"Unable to open server: {ex.Message}", PluginToastKind.Error);
                return Result.Succeeded;
            }
        }

        private static void CloseToast(PluginToast toast)
        {
            if (toast == null)
                return;

            try
            {
                toast.Close();
            }
            catch
            {
            }
        }
    }
}
