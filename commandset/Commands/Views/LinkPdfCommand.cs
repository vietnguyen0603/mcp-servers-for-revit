using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Views;

namespace RevitMCPCommandSet.Commands.Views
{
    public class LinkPdfCommand : JsonParameterCommandBase
    {
        public LinkPdfCommand(UIApplication uiApp)
            : base(new LinkPdfEventHandler(), uiApp, 120000)
        {
        }

        public override string CommandName => "link_pdf";
    }
}
