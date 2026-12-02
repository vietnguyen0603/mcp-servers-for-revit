using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Architecture
{
    public class SetFloorOffsetEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Set Floor Offset";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var heightAboveLevelMm = parameters.Value<double?>("heightAboveLevelMm")
                                    ?? throw new ArgumentException("'heightAboveLevelMm' is required (mm).");
            var floorIds = DocumentationUtils.RequireArray(parameters, "floorIds");
            var doc = uiDoc.Document;
            var results = DocumentationUtils.RunBatch(doc, "MCP: Set Floor Offset", floorIds,
                token => SetOffset(doc, token.Value<long>(), heightAboveLevelMm));
            return Ok($"Updated {results.Count(r => r.Value<bool>("success"))} of {results.Count} floor(s).",
                DocumentationUtils.Summarize(results));
        }

        private static object SetOffset(Document doc, long id, double heightAboveLevelMm)
        {
            var floor = doc.GetElement(id.ToRevitElementId()) as Floor
                        ?? throw new ArgumentException($"Element {id} is not a floor.");
            var parameter = floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)
                            ?? floor.LookupParameter("Height Above Level");
            if (parameter == null || parameter.StorageType != StorageType.Double || parameter.IsReadOnly)
                throw new ArgumentException($"Floor {id} has no writable Height Above Level parameter.");
            if (!parameter.Set(DocumentationUtils.MmToFeet(heightAboveLevelMm)))
                throw new InvalidOperationException($"Could not set the Height Above Level parameter on floor {id}.");

            doc.Regenerate();
            var box = floor.get_BoundingBox(null);
            return new JObject
            {
                ["id"] = floor.Id.GetValue(),
                ["offsetMm"] = DocumentationUtils.FeetToMm(parameter.AsDouble()),
                ["bboxMm"] = box == null ? null : new JObject
                {
                    ["min"] = Point(box.Min),
                    ["max"] = Point(box.Max)
                }
            };
        }

        private static JObject Point(XYZ point)
        {
            return new JObject
            {
                ["x"] = DocumentationUtils.FeetToMm(point.X),
                ["y"] = DocumentationUtils.FeetToMm(point.Y),
                ["z"] = DocumentationUtils.FeetToMm(point.Z)
            };
        }
    }
}
