using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Core;

namespace RevitMCPCommandSet.Commands.Core
{
    public class GetWireUnitsCommand : JsonParameterCommandBase
    {
        public GetWireUnitsCommand(UIApplication uiApp) : base(new GetWireUnitsEventHandler(), uiApp, 60000) { }

        public override string CommandName => "get_wire_units";
    }
}
