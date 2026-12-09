using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Structure;

namespace RevitMCPCommandSet.Commands.Structure
{
    public class GetRebarDataCommand : JsonParameterCommandBase
    {
        public GetRebarDataCommand(UIApplication uiApp) : base(new GetRebarDataEventHandler(), uiApp, 300000) { }
        public override string CommandName => "get_rebar_data";
    }
}
