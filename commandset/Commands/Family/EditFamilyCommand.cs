using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Families;

namespace RevitMCPCommandSet.Commands.Families
{
    public class EditFamilyCommand : JsonParameterCommandBase
    {
        public EditFamilyCommand(UIApplication uiApp)
            : base(new EditFamilyEventHandler(), uiApp, 600000)
        {
        }

        public override string CommandName => "edit_family";
    }
}
