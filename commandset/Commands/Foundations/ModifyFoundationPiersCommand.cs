using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Foundations;

namespace RevitMCPCommandSet.Commands.Foundations
{
    public class ModifyFoundationPiersCommand : JsonParameterCommandBase
    {
        public ModifyFoundationPiersCommand(UIApplication uiApp)
            : base(new ModifyFoundationPiersEventHandler(), uiApp, 120000)
        {
        }

        public override string CommandName => "modify_foundation_piers";
    }
}
