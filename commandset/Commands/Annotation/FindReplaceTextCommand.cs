using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Annotation;

namespace RevitMCPCommandSet.Commands.Annotation
{
    public class FindReplaceTextCommand : JsonParameterCommandBase
    {
        public FindReplaceTextCommand(UIApplication uiApp) : base(new FindReplaceTextEventHandler(), uiApp, 600000) { }

        public override string CommandName => "find_replace_text";
    }
}
