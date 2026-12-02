using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Views;

namespace RevitMCPCommandSet.Commands.Views
{
    public class ManageScopeBoxesCommand : JsonParameterCommandBase
    {
        public ManageScopeBoxesCommand(UIApplication uiApp)
            : base(new ManageScopeBoxesEventHandler(), uiApp, 300000)
        {
        }

        public override string CommandName => "manage_scope_boxes";
    }
}
