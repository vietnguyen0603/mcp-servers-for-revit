using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RegisterGeometry;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Services;
using RevitMCPCommandSet.Services.Modify;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Structure
{
    public class GetRebarDataEventHandler : JsonParameterEventHandler
    {
        private const double FeetPerMm = 1.0 / 304.8;

        public override string GetName() => "Get Rebar Data";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var document = uiDoc.Document;
            var view = ResolveView(document, parameters["view"] as JObject);
            var rebars = CollectRebar(document, view);
            var hosts = ResolveHosts(document, rebars, parameters["hosts"] as JObject);
            var byHost = rebars.GroupBy(r => r.GetHostId().GetValue()).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Id.GetValue()).ToList());
            var output = new JArray();
            var barCount = 0;
            var totalLength = 0.0;
            var verify = parameters.Value<bool?>("verify") ?? false;

            foreach (var host in hosts.OrderBy(h => h.Id.GetValue()))
            {
                byHost.TryGetValue(host.Id.GetValue(), out var hostBars);
                hostBars ??= new List<Rebar>();
                var bars = new JArray();
                var checkInputs = new List<RebarCheckInput>();
                foreach (var rebar in hostBars)
                {
                    var bar = DescribeBar(document, rebar, parameters["projection"] as JArray, view, out var checkInput, out var length);
                    bars.Add(bar);
                    checkInputs.Add(checkInput);
                    barCount += checkInput.Quantity;
                    totalLength += length * checkInput.Quantity;
                }

                var item = new JObject
                {
                    ["hostId"] = host.Id.GetValue(),
                    ["hostMark"] = Mark(host),
                    ["hostType"] = TypeName(document, host),
                    ["level"] = LevelName(document, host),
                    ["bbox"] = Bounds(host.get_BoundingBox(view) ?? host.get_BoundingBox(null)),
                    ["bars"] = bars
                };
                if (verify)
                {
                    var hostBounds = ToBounds(host.get_BoundingBox(null));
                    item["issues"] = new JArray(RebarChecks.VerifyHost(hostBounds, checkInputs));
                }
                output.Add(item);
            }

            var response = new JObject
            {
                ["success"] = true,
                ["hosts"] = output,
                ["summary"] = new JObject
                {
                    ["hostCount"] = output.Count,
                    ["barCount"] = barCount,
                    ["totalLength"] = totalLength
                }
            };
            return Ok($"Read {barCount} rebar bar(s) on {output.Count} host(s).", response);
        }

        private static List<Rebar> CollectRebar(Document document, View view)
        {
            var collector = view == null ? new FilteredElementCollector(document) : new FilteredElementCollector(document, view.Id);
            return collector.OfClass(typeof(Rebar)).Cast<Rebar>().OrderBy(r => r.Id.GetValue()).ToList();
        }

        private static List<Element> ResolveHosts(Document document, IEnumerable<Rebar> rebars, JObject request)
        {
            var defaults = rebars.Select(r => r.GetHostId()).Where(id => id != ElementId.InvalidElementId)
                .Select(document.GetElement).Where(host => host != null).ToList();
            if (request == null) return defaults;

            IEnumerable<Element> hosts;
            if (request["elementIds"] is JArray ids && ids.Count > 0)
                hosts = ids.Select(id => document.GetElement(id.Value<long>().ToRevitElementId())).Where(host => host != null);
            else
                hosts = new FilteredElementCollector(document).WhereElementIsNotElementType().ToElements();

            if (request["categories"] is JArray categories && categories.Count > 0)
            {
                var wanted = new HashSet<long>(categories.Values<string>().Select(CategoryId));
                hosts = hosts.Where(host => host.Category != null && wanted.Contains(host.Category.Id.GetValue()));
            }
            var prefix = request.Value<string>("markStartsWith");
            if (!string.IsNullOrEmpty(prefix)) hosts = hosts.Where(host => Mark(host).StartsWith(prefix, StringComparison.Ordinal));
            var commentsPrefix = request.Value<string>("commentsStartsWith");
            if (!string.IsNullOrEmpty(commentsPrefix)) hosts = hosts.Where(host => ModelSelectionUtils.Comments(host).StartsWith(commentsPrefix, StringComparison.Ordinal));
            var typeName = request.Value<string>("typeNameEquals");
            if (!string.IsNullOrWhiteSpace(typeName)) hosts = hosts.Where(host => string.Equals(TypeName(document, host), typeName, StringComparison.OrdinalIgnoreCase));
            if (request["level"] != null)
            {
                var level = ModelSelectionUtils.ResolveLevel(ModelSelectionUtils.SortedLevels(document), request["level"], "hosts.level");
                hosts = hosts.Where(host => ModelSelectionUtils.GetLevelId(host).GetValue() == level.Id.GetValue());
            }
            return hosts.Distinct(new ElementIdComparer()).ToList();
        }

        private static long CategoryId(string name)
        {
            var enumName = name.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) ? name : "OST_" + name;
            if (!Enum.TryParse(enumName, true, out BuiltInCategory category)) throw new ArgumentException($"Unknown category '{name}'.");
            return (long)category;
        }

        private static JObject DescribeBar(Document document, Rebar rebar, JArray projection, View view, out RebarCheckInput checkInput, out double lengthMm)
        {
            var type = document.GetElement(rebar.GetTypeId()) as RebarBarType;
            var quantity = rebar.Quantity;
            lengthMm = (quantity > 0 ? rebar.TotalLength / quantity : rebar.TotalLength) / FeetPerMm;
            var box = rebar.get_BoundingBox(view) ?? rebar.get_BoundingBox(null);
            checkInput = new RebarCheckInput(ToBounds(box), lengthMm, quantity);
            var shape = document.GetElement(rebar.GetShapeId());
            var item = new JObject
            {
                ["id"] = rebar.Id.GetValue(),
                ["diameter"] = type?.get_Parameter(BuiltInParameter.REBAR_BAR_DIAMETER)?.AsDouble() / FeetPerMm ?? 0,
                ["shape"] = shape?.Name ?? string.Empty,
                ["quantity"] = quantity,
                ["length"] = lengthMm
            };
            if (projection != null)
            {
                foreach (var name in projection.Values<string>().Where(name => !string.IsNullOrWhiteSpace(name)))
                {
                    var parameter = rebar.LookupParameter(name) ?? type?.LookupParameter(name);
                    if (parameter != null) item[name] = ParameterValue(parameter);
                }
            }
            return item;
        }

        private static View ResolveView(Document document, JObject request)
        {
            if (request == null || request["id"] == null) return null;
            return document.GetElement(request.Value<long>("id").ToRevitElementId()) as View
                   ?? throw new ArgumentException($"View {request["id"]} was not found.");
        }

        private static string Mark(Element element) => element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? string.Empty;
        private static string TypeName(Document document, Element element) => document.GetElement(element.GetTypeId())?.Name ?? element.Name;
        private static string LevelName(Document document, Element element) => (document.GetElement(ModelSelectionUtils.GetLevelId(element)) as Level)?.Name ?? string.Empty;
        private static JToken ParameterValue(Parameter parameter) => parameter.StorageType == StorageType.Double ? parameter.AsDouble() / FeetPerMm :
            parameter.StorageType == StorageType.Integer ? parameter.AsInteger() : parameter.AsString() ?? parameter.AsValueString() ?? string.Empty;
        private static JObject Bounds(BoundingBoxXYZ box) => box == null ? null : new JObject { ["min"] = Point(box.Min), ["max"] = Point(box.Max) };
        private static JObject Point(XYZ point) => new JObject { ["x"] = point.X / FeetPerMm, ["y"] = point.Y / FeetPerMm, ["z"] = point.Z / FeetPerMm };
        private static RebarBounds? ToBounds(BoundingBoxXYZ box) => box == null ? null : new RebarBounds(box.Min.X / FeetPerMm, box.Min.Y / FeetPerMm, box.Min.Z / FeetPerMm, box.Max.X / FeetPerMm, box.Max.Y / FeetPerMm, box.Max.Z / FeetPerMm);

        private sealed class ElementIdComparer : IEqualityComparer<Element>
        {
            public bool Equals(Element x, Element y) => x?.Id.GetValue() == y?.Id.GetValue();
            public int GetHashCode(Element item) => item.Id.GetValue().GetHashCode();
        }
    }
}
