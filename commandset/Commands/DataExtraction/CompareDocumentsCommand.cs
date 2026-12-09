using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.DataExtraction;

namespace RevitMCPCommandSet.Commands.DataExtraction
{
    public class CompareDocumentsCommand : JsonParameterCommandBase
    {
        public CompareDocumentsCommand(UIApplication uiApp)
            : base(new CompareDocumentsEventHandler(), uiApp, 300000)
        {
        }

        public override string CommandName => "compare_documents";
    }
}
