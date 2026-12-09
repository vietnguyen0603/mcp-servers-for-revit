using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.DataExtraction.Query;

namespace RevitMCPCommandSet.Commands.DataExtraction
{
    public class QueryElementsCommand : JsonParameterCommandBase
    {
        public QueryElementsCommand(UIApplication uiApp) : base(new QueryElementsEventHandler(), uiApp, 120000) { }
        public override string CommandName => "query_elements";
    }
}
