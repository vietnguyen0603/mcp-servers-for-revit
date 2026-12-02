using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;

namespace revit_mcp_plugin.Core
{
    [Transaction(TransactionMode.Manual)]
    public class MCPServiceConnection : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                // Obtain socket service.
                SocketService service = SocketService.Instance;

                if (service.IsRunning)
                {
                    service.Stop();
                    Application.UpdateServiceToggle(false, service.Port);
                    TaskDialog.Show("revitMCP", "Close Server");
                }
                else
                {
                    service.Initialize(commandData.Application);
                    Application.UpdateServiceToggle(false, service.Port);
                    SocketStartResult result = service.Start();
                    if (result.Succeeded)
                    {
                        Application.UpdateServiceToggle(true, service.Port);
                        TaskDialog.Show("revitMCP", "Open Server");
                    }
                    else
                    {
                        TaskDialog.Show("revitMCP", result.ErrorMessage);
                    }
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                SocketService.Instance.ReportError(ex.Message);
                TaskDialog.Show("revitMCP", $"Unable to open server: {ex.Message}");
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
