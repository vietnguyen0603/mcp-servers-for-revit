using Autodesk.Revit.UI;
using RevitMCPCommandSet.Services.Framing;

namespace RevitMCPCommandSet.Commands.Framing
{
    public class SplitElementCommand : JsonParameterCommandBase
    {
        public SplitElementCommand(UIApplication uiApp) : base(new SplitElementEventHandler(), uiApp, 600000) { }
        public override string CommandName => "split_element";
    }
}
