using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Views
{
    public class GetViewDetailsEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Get View Details";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var units = WireUnits.Resolve(doc);
            var requestedIds = parameters["viewIds"]?.ToObject<List<long>>();
            var ids = requestedIds == null ? null : new HashSet<long>(requestedIds);
            var nameContains = parameters.Value<string>("nameContains");
            var limit = Math.Max(1, Math.Min(parameters.Value<int?>("limit") ?? 500, 5000));

            var matching = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => ids == null || ids.Contains(v.Id.GetValue()))
                .Where(v => string.IsNullOrEmpty(nameContains) ||
                            v.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(v => v.Id.GetValue())
                .ToList();

            var views = matching.Take(limit).Select(view => Describe(view, units)).ToList();
            return Ok($"Found {matching.Count} views.", new
            {
                views,
                total = matching.Count,
                truncated = matching.Count > views.Count
            });
        }

        private static object Describe(View view, WireUnits units)
        {
            var level = (view as ViewPlan)?.GenLevel;
            var cropActive = false;
            var cropVisible = false;
            BoundingBoxXYZ cropBox = null;
            try
            {
                cropActive = view.CropBoxActive;
                cropVisible = view.CropBoxVisible;
                if (cropActive)
                    cropBox = view.CropBox;
            }
            catch (InvalidOperationException)
            {
            }

            BoundingBoxXYZ boundingBox = null;
            try
            {
                boundingBox = view.get_BoundingBox(null);
            }
            catch (InvalidOperationException)
            {
            }

            var result = new JObject
            {
                ["id"] = view.Id.GetValue(),
                ["name"] = view.Name,
                ["viewType"] = view.ViewType.ToString(),
                ["isTemplate"] = view.IsTemplate,
                ["scale"] = view.Scale,
                ["level"] = level == null ? null : new JObject
                {
                    ["name"] = level.Name,
                    [units.Key("elevationMm")] = units.FromInternal(level.Elevation)
                },
                ["viewTemplateId"] = view.ViewTemplateId == ElementId.InvalidElementId
                    ? (long?)null
                    : view.ViewTemplateId.GetValue(),
                ["cropBox"] = Box(cropBox, units),
                ["cropActive"] = cropActive,
                ["cropVisible"] = cropVisible,
                ["bbox"] = Box(boundingBox, units)
            };
            if (units.IsImperial) result["units"] = "ft";
            return result;
        }

        private static JToken Box(BoundingBoxXYZ box, WireUnits units)
        {
            return box == null ? null : new JObject
            {
                [units.Key("minMm")] = JToken.FromObject(units.Point(box.Min)),
                [units.Key("maxMm")] = JToken.FromObject(units.Point(box.Max))
            };
        }
    }
}
