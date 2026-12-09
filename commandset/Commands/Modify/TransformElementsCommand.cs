using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Modify;

namespace RevitMCPCommandSet.Commands.Modify
{
    public class TransformElementsCommand : JsonParameterCommandBase
    {
        public TransformElementsCommand(UIApplication uiApp) : base(new TransformElementsEventHandler(), uiApp, 600000) { }
        public override string CommandName => "transform_elements";
    }
}
