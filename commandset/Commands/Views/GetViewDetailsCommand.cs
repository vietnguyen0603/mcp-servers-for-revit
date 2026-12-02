using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Views;

namespace RevitMCPCommandSet.Commands.Views
{
    public class GetViewDetailsCommand : JsonParameterCommandBase
    {
        public GetViewDetailsCommand(UIApplication uiApp)
            : base(new GetViewDetailsEventHandler(), uiApp, 30000)
        {
        }

        public override string CommandName => "get_view_details";
    }
}
