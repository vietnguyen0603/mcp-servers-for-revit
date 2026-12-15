using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Views
{
    public class ManageScopeBoxesEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Manage Scope Boxes";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var units = WireUnits.Resolve(doc);
            var actions = DocumentationUtils.RequireArray(parameters, "actions");
            var results = DocumentationUtils.RunBatch(doc, "MCP: Manage Scope Boxes", actions,
                action => RunAction(doc, action as JObject ?? throw new ArgumentException("Each action must be an object."), units));
            return Ok($"Completed {results.Count(result => result.Value<bool>("success"))} of {results.Count} scope box actions.",
                new { results });
        }

        private static object RunAction(Document doc, JObject action, WireUnits units)
        {
            switch (action.Value<string>("action")?.Trim().ToLowerInvariant())
            {
                case "list":
                    var result = new JObject { ["scopeBoxes"] = JArray.FromObject(ScopeBoxes(doc).Select(box => Describe(box, units)).ToList()) };
                    if (units.IsImperial) result["units"] = "ft";
                    return result;
                case "resize":
                    return Resize(doc, action);
                case "delete":
                    return Delete(doc, action);
                default:
                    throw new ArgumentException("'action' must be 'list', 'resize', or 'delete'.");
            }
        }

        private static object Resize(Document doc, JObject action)
        {
            var id = DocumentationUtils.ReadId(action, "scopeBoxId")
                     ?? throw new ArgumentException("'scopeBoxId' is required.");
            if (action["minMm"] == null && action["maxMm"] == null)
                throw new ArgumentException("Give 'minMm' or 'maxMm' to resize a scope box.");
            if (FindScopeBox(doc, id) == null)
                throw new ArgumentException($"Scope box {id} was not found.");

            throw new NotSupportedException("Resizing scope boxes is not supported by the Revit API versions supported by this command set; no changes were made.");
        }

        private static object Delete(Document doc, JObject action)
        {
            if (!(action["scopeBoxIds"] is JArray ids))
                throw new ArgumentException("'scopeBoxIds' must be an array.");

            var deleted = new JArray();
            var notFound = new JArray();
            foreach (var token in ids)
            {
                if (token.Type != JTokenType.Integer)
                    throw new ArgumentException("Each scopeBoxIds item must be an integer.");
                var id = token.Value<long>();
                if (id <= 0 || FindScopeBox(doc, id) == null)
                {
                    notFound.Add(id);
                    continue;
                }

                var removed = doc.Delete(id.ToRevitElementId());
                if (removed.Any(removedId => removedId.GetValue() == id))
                    deleted.Add(id);
                else
                    notFound.Add(id);
            }
            return new { deleted, notFound };
        }

        private static IEnumerable<Element> ScopeBoxes(Document doc)
        {
            return new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_VolumeOfInterest)
                .WhereElementIsNotElementType()
                .OrderBy(element => element.Id.GetValue());
        }

        private static Element FindScopeBox(Document doc, long id)
        {
            var element = doc.GetElement(id.ToRevitElementId());
            return element != null && DocumentationUtils.IsCategory(element, BuiltInCategory.OST_VolumeOfInterest)
                ? element
                : null;
        }

        private static object Describe(Element scopeBox, WireUnits units)
        {
            var box = scopeBox.get_BoundingBox(null);
            return new JObject
            {
                ["id"] = scopeBox.Id.GetValue(),
                ["name"] = scopeBox.Name,
                [units.Key("bboxMm")] = box == null ? null : new JObject
                {
                    ["min"] = JToken.FromObject(units.Point(box.Min)),
                    ["max"] = JToken.FromObject(units.Point(box.Max))
                }
            };
        }
    }
}
