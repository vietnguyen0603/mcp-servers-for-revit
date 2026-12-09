using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.DataExtraction.Query;

namespace RevitMCPCommandSet.Commands.DataExtraction
{
    public class ExportElementDataCommand : JsonParameterCommandBase
    {
        public ExportElementDataCommand(UIApplication uiApp) : base(new ExportElementDataEventHandler(), uiApp, 600000) { }
        public override string CommandName => "export_element_data";
    }
}
