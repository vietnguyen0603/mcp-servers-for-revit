using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Foundations
{
    public class ModifyFoundationPiersEventHandler : JsonParameterEventHandler
    {
        private static readonly string[] DefaultLengthParameters = { "Pile Length", "Depth", "Length", "L" };

        public override string GetName() => "Modify Foundation Piers";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var filter = parameters["filter"] as JObject
                         ?? throw new ArgumentException("'filter' is required.");
            var set = parameters["set"] as JObject
                      ?? throw new ArgumentException("'set' is required.");
            var doc = uiDoc.Document;
            var units = WireUnits.Resolve(doc);
            var piers = FindPiers(doc, filter).OrderBy(p => p.Id.GetValue()).ToList();

            if (parameters.Value<bool?>("dryRun") ?? false)
            {
                return Ok($"Dry run: {piers.Count} foundation pier(s) match.", new JObject
                {
                    ["matched"] = new JArray(piers.Select(p => Describe(p, units))),
                    ["total"] = piers.Count
                });
            }

            var target = ResolveTarget(doc, set);
            var results = DocumentationUtils.RunBatch(doc, "MCP: Modify Foundation Piers", new JArray(piers.Select(p => p.Id.GetValue())),
                token => Modify(doc, doc.GetElement(token.Value<long>().ToRevitElementId()) as FamilyInstance, target, set, units));
            return Ok($"Modified {results.Count(r => r.Value<bool>("success"))} of {results.Count} foundation pier(s).",
                DocumentationUtils.Summarize(results));
        }

        private static IEnumerable<FamilyInstance> FindPiers(Document doc, JObject filter)
        {
            var familyName = filter.Value<string>("familyName");
            var typeName = filter.Value<string>("typeName");
            var mark = filter.Value<string>("mark");
            var levelName = filter.Value<string>("levelName");
            return new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
                .Where(IsFoundationPier)
                .Where(p => Matches(p.Symbol.FamilyName, familyName))
                .Where(p => Matches(p.Symbol.Name, typeName))
                .Where(p => Matches(Mark(p), mark))
                .Where(p => Matches(LevelName(doc, p), levelName));
        }

        private static object Modify(Document doc, FamilyInstance pier, FamilySymbol target, JObject set, WireUnits units)
        {
            if (pier == null || !IsFoundationPier(pier))
                throw new ArgumentException("The matched element is no longer a structural foundation pier.");

            var warnings = new JArray();
            var changed = new JArray();
            if (target != null)
            {
                if (!IsStructuralFoundation(target))
                    warnings.Add("The requested type is not a Structural Foundations type; type was not changed.");
                else if (!string.Equals(pier.Symbol.FamilyName, target.FamilyName, StringComparison.OrdinalIgnoreCase))
                    warnings.Add($"Type '{target.Name}' belongs to family '{target.FamilyName}', not '{pier.Symbol.FamilyName}'; type was not changed.");
                else if (pier.Symbol.Id != target.Id)
                {
                    pier.ChangeTypeId(target.Id);
                    changed.Add("type");
                }
            }

            var length = set.Value<double?>(units.Key("lengthMm"));
            if (length.HasValue)
            {
                var names = string.IsNullOrWhiteSpace(set.Value<string>("lengthParameter"))
                    ? DefaultLengthParameters
                    : new[] { set.Value<string>("lengthParameter") };
                if (length <= 0)
                    throw new ArgumentException($"'{units.Key("lengthMm")}' must be positive ({units.WireUnit}).");
                if (!SetLength(pier, names, units.ToInternal(length.Value), out var name))
                    warnings.Add($"No writable length parameter was found ({string.Join(", ", names)}).");
                else
                    changed.Add(name);
            }

            doc.Regenerate();
            var result = Describe(pier, units);
            result["changed"] = changed;
            if (warnings.Count > 0) result["warnings"] = warnings;
            return result;
        }

        private static JObject Describe(FamilyInstance pier, WireUnits units)
        {
            var result = new JObject
            {
                ["id"] = pier.Id.GetValue(),
                ["familyName"] = pier.Symbol.FamilyName,
                ["typeName"] = pier.Symbol.Name,
                ["mark"] = Mark(pier)
            };
            var length = FindLength(pier, DefaultLengthParameters);
            if (length != null) result[units.Key("lengthMm")] = units.FromInternal(length.Value.parameter.AsDouble());
            if (units.IsImperial) result["units"] = units.WireUnit;
            return result;
        }

        private static FamilySymbol ResolveTarget(Document doc, JObject set)
        {
            var typeId = DocumentationUtils.ReadId(set, "typeId");
            var familyName = set.Value<string>("familyName");
            var typeName = set.Value<string>("typeName");
            if (typeId != null)
                return doc.GetElement(typeId.Value.ToRevitElementId()) as FamilySymbol
                       ?? throw new ArgumentException($"typeId {typeId} is not a family type.");
            if (string.IsNullOrWhiteSpace(familyName) && string.IsNullOrWhiteSpace(typeName)) return null;
            if (string.IsNullOrWhiteSpace(familyName) || string.IsNullOrWhiteSpace(typeName))
                throw new ArgumentException("Give both familyName and typeName when setting a type.");
            return new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                       .FirstOrDefault(s => Matches(s.FamilyName, familyName) && Matches(s.Name, typeName))
                   ?? throw new ArgumentException($"Type '{typeName}' in family '{familyName}' was not found.");
        }

        private static bool SetLength(FamilyInstance pier, IEnumerable<string> names, double value, out string setName)
        {
            foreach (var name in names)
            {
                var parameter = pier.LookupParameter(name);
                if (parameter != null && parameter.StorageType == StorageType.Double && !parameter.IsReadOnly && parameter.Set(value))
                {
                    setName = name;
                    return true;
                }
            }
            setName = null;
            return false;
        }

        private static (Parameter parameter, string name)? FindLength(FamilyInstance pier, IEnumerable<string> names)
        {
            foreach (var name in names)
            {
                var parameter = pier.LookupParameter(name);
                if (parameter != null && parameter.StorageType == StorageType.Double) return (parameter, name);
            }
            return null;
        }

        private static bool IsFoundationPier(FamilyInstance instance)
        {
            return IsStructuralFoundation(instance.Symbol) || instance.StructuralType == StructuralType.Footing;
        }

        private static bool IsStructuralFoundation(FamilySymbol symbol)
        {
            return DocumentationUtils.IsCategory(symbol, BuiltInCategory.OST_StructuralFoundation);
        }

        private static string Mark(Element element)
        {
            return element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString()
                   ?? element.LookupParameter("Mark")?.AsString();
        }

        private static string LevelName(Document doc, Element element)
        {
            var level = doc.GetElement(element.LevelId) as Level;
            if (level != null) return level.Name;
            var parameter = element.get_Parameter(BuiltInParameter.FAMILY_LEVEL_PARAM);
            return (doc.GetElement(parameter?.AsElementId()) as Level)?.Name;
        }

        private static bool Matches(string value, string expected)
        {
            return string.IsNullOrWhiteSpace(expected) || string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}
