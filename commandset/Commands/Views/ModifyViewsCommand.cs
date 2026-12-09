using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Views;

namespace RevitMCPCommandSet.Commands.Views
{
    public class ModifyViewsCommand : JsonParameterCommandBase
    {
        public ModifyViewsCommand(UIApplication uiApp) : base(new ModifyViewsEventHandler(), uiApp, 600000) { }
        public override string CommandName => "modify_views";
    }
}
