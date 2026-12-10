using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Views;

namespace RevitMCPCommandSet.Commands.Views
{
    public class FindViewportIssuesCommand : JsonParameterCommandBase
    {
        public FindViewportIssuesCommand(UIApplication uiApp)
            : base(new FindViewportIssuesEventHandler(), uiApp, 60000)
        {
        }

        public override string CommandName => "find_viewport_issues";
    }
}
