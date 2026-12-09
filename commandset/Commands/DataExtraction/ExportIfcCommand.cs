using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.DataExtraction;

namespace RevitMCPCommandSet.Commands.DataExtraction
{
    public class ExportIfcCommand : JsonParameterCommandBase
    {
        public ExportIfcCommand(UIApplication uiApp) : base(new ExportIfcEventHandler(), uiApp, 1800000) { }
        public override string CommandName => "export_ifc";
    }
}
