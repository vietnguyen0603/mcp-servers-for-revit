using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Services.Modify;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.DataExtraction.Query
{
    public sealed class ElementQueryResult
    {
        public List<JObject> Records { get; } = new List<JObject>();
        public int Total { get; set; }
        public WireUnits WireUnits { get; set; }
    }

    public sealed class ElementQueryService
    {
        public ElementQueryResult Query(Document doc, JObject input, View view = null)
        {
            Validate(input);
            var wireUnits = WireUnits.Resolve(doc);
            var elements = Collect(doc, input, view).Where(e => Matches(doc, e, input, wireUnits)).ToList();
            if (string.IsNullOrWhiteSpace(input.Value<string>("sort")))
            {
                elements = elements.OrderBy(e => (doc.GetElement(ModelSelectionUtils.GetLevelId(e)) as Level)?.Elevation ?? double.MinValue)
                    .ThenBy(e => MarkPrefix(ModelSelectionUtils.Mark(e)), StringComparer.Ordinal)
                    .ThenBy(e => ModelSelectionUtils.Mark(e), StringComparer.Ordinal)
                    .ThenBy(e => e.Id.GetValue()).ToList();
            }
            var records = elements.Select(e => Project(doc, e, input, view, wireUnits)).ToList();
            Sort(records, input.Value<string>("sort"));
            var result = new ElementQueryResult { Total = records.Count, WireUnits = wireUnits };
            var offset = Math.Max(0, input.Value<int?>("offset") ?? 0);
            var limit = Math.Min(20000, Math.Max(0, input.Value<int?>("limit") ?? 2000));
            result.Records.AddRange(records.Skip(offset).Take(limit));
            return result;
        }

        private static void Validate(JObject input)
        {
            if (input["elementIds"] is JArray ids && ids.Count > 100000) throw new ArgumentException("elementIds cannot exceed 100000 items.");
            if (input["projection"] is JArray projection && projection.Count > 64) throw new ArgumentException("projection cannot exceed 64 items.");
            if (input["filters"] is JArray filters && filters.Count > 64) throw new ArgumentException("filters cannot exceed 64 items.");
        }

        private static IEnumerable<Element> Collect(Document doc, JObject input, View view)
        {
            IEnumerable<Element> elements;
            if (input["elementIds"] is JArray idTokens && idTokens.Count > 0)
            {
                elements = idTokens.Select(t => doc.GetElement(t.Value<long>().ToRevitElementId())).Where(e => e != null);
            }
            else
            {
                var collector = view == null ? new FilteredElementCollector(doc) : new FilteredElementCollector(doc, view.Id);
                elements = collector.WhereElementIsNotElementType().ToElements();
            }

            var categories = ReadCategories(doc, input["categories"] as JArray);
            if (categories.Count > 0) elements = elements.Where(e => e.Category != null && categories.Contains(e.Category.Id.GetValue()));
            if (input["classes"] is JArray classes && classes.Count > 0)
            {
                var wanted = new HashSet<string>(classes.Values<string>(), StringComparer.OrdinalIgnoreCase);
                elements = elements.Where(e => wanted.Contains(e.GetType().Name));
            }
            return elements.Where(e => !(e is ElementType) && e.Category != null);
        }

        private static HashSet<long> ReadCategories(Document doc, JArray tokens)
        {
            var result = new HashSet<long>();
            if (tokens == null) return result;
            foreach (var token in tokens)
            {
                var name = token.Value<string>() ?? string.Empty;
                var enumName = name.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) ? name : "OST_" + name;
                if (!Enum.TryParse(enumName, true, out BuiltInCategory category)) throw new ArgumentException($"Unknown category '{name}'.");
                var match = doc.Settings.Categories.Cast<Category>().FirstOrDefault(c => c.Id.GetValue() == (long)category);
                if (match == null) throw new ArgumentException($"Category '{name}' is unavailable in this document.");
                result.Add(match.Id.GetValue());
            }
            return result;
        }

        private static bool Matches(Document doc, Element element, JObject input, WireUnits wireUnits)
        {
            var mark = ModelSelectionUtils.Mark(element);
            if (!string.IsNullOrEmpty(input.Value<string>("markStartsWith")) && !mark.StartsWith(input.Value<string>("markStartsWith"), StringComparison.Ordinal)) return false;
            var comments = ModelSelectionUtils.Comments(element);
            if (input.Value<string>("commentsEquals") != null && !string.Equals(comments, input.Value<string>("commentsEquals"), StringComparison.Ordinal)) return false;
            if (!string.IsNullOrEmpty(input.Value<string>("commentsStartsWith")) && !comments.StartsWith(input.Value<string>("commentsStartsWith"), StringComparison.Ordinal)) return false;
            if (!string.IsNullOrEmpty(input.Value<string>("typeNameEquals")) && !string.Equals(ModelSelectionUtils.TypeName(doc, element), input.Value<string>("typeNameEquals"), StringComparison.OrdinalIgnoreCase)) return false;
            if (input["level"] != null)
            {
                var level = ModelSelectionUtils.ResolveLevel(ModelSelectionUtils.SortedLevels(doc), input["level"], "level");
                if (ModelSelectionUtils.GetLevelId(element).GetValue() != level.Id.GetValue()) return false;
            }
            if (!(input["filters"] is JArray filters)) return true;
            return filters.All(token => MatchesParameter(element, (JObject)token, wireUnits));
        }

        private static bool MatchesParameter(Element element, JObject filter, WireUnits wireUnits)
        {
            var parameter = FindParameter(element, filter.Value<string>("parameter"));
            if (parameter == null) return false;
            var op = filter.Value<string>("op");
            var value = filter["value"];
            var text = ParameterText(parameter, wireUnits);
            switch (op)
            {
                case "equals": return string.Equals(text, value?.ToString(), StringComparison.OrdinalIgnoreCase);
                case "contains": return text.IndexOf(value?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase) >= 0;
                case "startsWith": return text.StartsWith(value?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                case "greaterThan": return NumericValue(parameter, wireUnits) > value.Value<double>();
                case "lessThan": return NumericValue(parameter, wireUnits) < value.Value<double>();
                default: throw new ArgumentException($"Unsupported filter op '{op}'.");
            }
        }

        private static JObject Project(Document doc, Element element, JObject input, View view, WireUnits wireUnits)
        {
            var levelId = ModelSelectionUtils.GetLevelId(element);
            var record = new JObject
            {
                ["id"] = element.Id.GetValue(),
                ["category"] = ModelSelectionUtils.CategoryKey(element),
                ["type"] = ModelSelectionUtils.TypeName(doc, element),
                ["level"] = ModelSelectionUtils.LevelName(doc, levelId),
                ["mark"] = ModelSelectionUtils.Mark(element)
            };
            var requested = input["projection"] as JArray;
            var parameterNames = requested == null ? new[] { "Id", "Category", "Type", "Level", "Mark" } : requested.Values<string>();
            var values = new JObject();
            foreach (var name in parameterNames)
            {
                var parameter = FindParameter(element, name);
                if (parameter != null) values[name] = ParameterToken(parameter, wireUnits);
            }
            if (values.HasValues) record["parameters"] = values;
            var geometry = input["includeGeometry"] as JObject;
            if (geometry?.Value<bool?>("boundingBox") == true)
            {
                var box = element.get_BoundingBox(view);
                if (box != null) record["boundingBox"] = Box(box, wireUnits);
            }
            if (geometry?.Value<bool?>("location") == true && element.Location != null) record["location"] = Location(element.Location, wireUnits);
            return record;
        }

        private static Parameter FindParameter(Element element, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (Enum.TryParse(name, true, out BuiltInParameter builtIn)) return element.get_Parameter(builtIn);
            return element.LookupParameter(name);
        }

        private static JToken ParameterToken(Parameter parameter, WireUnits wireUnits)
        {
            switch (parameter.StorageType)
            {
                case StorageType.Double: return ToWire(parameter.AsDouble(), wireUnits);
                case StorageType.Integer: return parameter.AsInteger();
                case StorageType.ElementId: return parameter.AsElementId()?.GetValue() ?? -1;
                default: return parameter.AsString() ?? parameter.AsValueString() ?? string.Empty;
            }
        }

        private static string ParameterText(Parameter parameter, WireUnits wireUnits) => ParameterToken(parameter, wireUnits).ToString();
        private static double NumericValue(Parameter parameter, WireUnits wireUnits)
        {
            if (parameter.StorageType == StorageType.Double) return ToWire(parameter.AsDouble(), wireUnits);
            if (parameter.StorageType == StorageType.Integer) return parameter.AsInteger();
            return double.TryParse(ParameterText(parameter, wireUnits), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var result) ? result : double.NaN;
        }

        private static JObject Box(BoundingBoxXYZ box, WireUnits wireUnits) => new JObject { ["min"] = Point(box.Min, wireUnits), ["max"] = Point(box.Max, wireUnits) };
        private static JObject Point(XYZ point, WireUnits wireUnits) => new JObject { ["x"] = ToWire(point.X, wireUnits), ["y"] = ToWire(point.Y, wireUnits), ["z"] = ToWire(point.Z, wireUnits) };
        private static double ToWire(double feet, WireUnits wireUnits) => wireUnits.IsImperial ? feet : feet * 304.8;
        private static JToken Location(Location location, WireUnits wireUnits)
        {
            if (location is LocationPoint point) return Point(point.Point, wireUnits);
            if (location is LocationCurve curve) return new JObject { ["start"] = Point(curve.Curve.GetEndPoint(0), wireUnits), ["end"] = Point(curve.Curve.GetEndPoint(1), wireUnits) };
            return JValue.CreateNull();
        }

        private static void Sort(List<JObject> records, string sort)
        {
            if (string.IsNullOrWhiteSpace(sort)) return;
            Func<JObject, string> key = r => Value(r, sort) + "\u0001" + Value(r, "mark") + "\u0001" + r["id"];
            records.Sort((a, b) => string.CompareOrdinal(key(a), key(b)));
        }

        private static string Value(JObject record, string name) => record[name]?.ToString() ?? record["parameters"]?[name]?.ToString() ?? string.Empty;
        private static string MarkPrefix(string mark)
        {
            var index = mark.IndexOf('.');
            return index < 0 ? mark : mark.Substring(0, index);
        }
    }
}
