using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Core;

namespace RevitMCPCommandSet.Commands.Core
{
    public class GetRevitSessionCommand : JsonParameterCommandBase
    {
        public GetRevitSessionCommand(UIApplication uiApp) : base(new GetRevitSessionEventHandler(), uiApp, 60000) { }

        public override string CommandName => "get_revit_session";
    }
}
