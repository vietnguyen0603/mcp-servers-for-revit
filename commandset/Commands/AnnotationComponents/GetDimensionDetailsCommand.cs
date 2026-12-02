using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.AnnotationComponents;

namespace RevitMCPCommandSet.Commands.AnnotationComponents
{
    public class GetDimensionDetailsCommand : JsonParameterCommandBase
    {
        public GetDimensionDetailsCommand(UIApplication uiApp)
            : base(new GetDimensionDetailsEventHandler(), uiApp, 30000)
        {
        }

        public override string CommandName => "get_dimension_details";
    }
}
