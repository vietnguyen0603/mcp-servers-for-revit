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
            var doc = uiDoc.Document;
            var units = WireUnits.Resolve(doc);
            var heightAboveLevel = parameters.Value<double?>(units.Key("heightAboveLevelMm"))
                                   ?? throw new ArgumentException($"'{units.Key("heightAboveLevelMm")}' is required ({units.WireUnit}).");
            var floorIds = DocumentationUtils.RequireArray(parameters, "floorIds");
            var results = DocumentationUtils.RunBatch(doc, "MCP: Set Floor Offset", floorIds,
                token => SetOffset(doc, token.Value<long>(), heightAboveLevel, units));
            return Ok($"Updated {results.Count(r => r.Value<bool>("success"))} of {results.Count} floor(s).",
                DocumentationUtils.Summarize(results));
        }

        private static object SetOffset(Document doc, long id, double heightAboveLevel, WireUnits units)
        {
            var floor = doc.GetElement(id.ToRevitElementId()) as Floor
                        ?? throw new ArgumentException($"Element {id} is not a floor.");
            var parameter = floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)
                            ?? floor.LookupParameter("Height Above Level");
            if (parameter == null || parameter.StorageType != StorageType.Double || parameter.IsReadOnly)
                throw new ArgumentException($"Floor {id} has no writable Height Above Level parameter.");
            if (!parameter.Set(units.ToInternal(heightAboveLevel)))
                throw new InvalidOperationException($"Could not set the Height Above Level parameter on floor {id}.");

            doc.Regenerate();
            var box = floor.get_BoundingBox(null);
            var result = new JObject
            {
                ["id"] = floor.Id.GetValue(),
                [units.Key("offsetMm")] = units.FromInternal(parameter.AsDouble()),
                [units.Key("bboxMm")] = box == null ? null : new JObject
                {
                    ["min"] = Point(box.Min, units),
                    ["max"] = Point(box.Max, units)
                }
            };
            if (units.IsImperial) result["units"] = units.WireUnit;
            return result;
        }

        private static JObject Point(XYZ point, WireUnits units)
        {
            return new JObject
            {
                ["x"] = units.FromInternal(point.X),
                ["y"] = units.FromInternal(point.Y),
                ["z"] = units.FromInternal(point.Z)
            };
        }
    }
}
