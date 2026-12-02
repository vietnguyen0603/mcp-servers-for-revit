using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Architecture;

namespace RevitMCPCommandSet.Commands.Architecture
{
    public class ManageWallTypesCommand : JsonParameterCommandBase
    {
        public ManageWallTypesCommand(UIApplication uiApp)
            : base(new ManageWallTypesEventHandler(), uiApp, 300000)
        {
        }

        public override string CommandName => "manage_wall_types";
    }
}
