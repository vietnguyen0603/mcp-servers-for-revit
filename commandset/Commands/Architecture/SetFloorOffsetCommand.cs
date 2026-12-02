using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Architecture;

namespace RevitMCPCommandSet.Commands.Architecture
{
    public class SetFloorOffsetCommand : JsonParameterCommandBase
    {
        public SetFloorOffsetCommand(UIApplication uiApp)
            : base(new SetFloorOffsetEventHandler(), uiApp, 120000)
        {
        }

        public override string CommandName => "set_floor_offset";
    }
}
