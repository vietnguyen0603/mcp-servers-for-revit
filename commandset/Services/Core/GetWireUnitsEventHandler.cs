using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Core
{
    public class GetWireUnitsEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Get Wire Units";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            return Build(uiDoc.Document);
        }

        protected override AIResult<object> RunWithApplication(UIApplication app, JObject parameters)
        {
            return Build(app.ActiveUIDocument?.Document);
        }

        private static AIResult<object> Build(Document document)
        {
            var units = WireUnits.Resolve(document);
            return Ok("Wire units resolved.", new JObject
            {
                ["wireUnit"] = units.WireUnit,
                ["imperial"] = units.IsImperial,
                ["lengthUnitTypeId"] = units.LengthUnitTypeId,
                ["documentId"] = document == null ? null : (long?)document.GetHashCode()
            });
        }
    }
}
