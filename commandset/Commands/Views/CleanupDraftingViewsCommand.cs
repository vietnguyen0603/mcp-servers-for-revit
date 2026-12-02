using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Views;

namespace RevitMCPCommandSet.Commands.Views
{
    public class CleanupDraftingViewsCommand : JsonParameterCommandBase
    {
        public CleanupDraftingViewsCommand(UIApplication uiApp)
            : base(new CleanupDraftingViewsEventHandler(), uiApp, 120000)
        {
        }

        public override string CommandName => "cleanup_drafting_views";
    }
}
