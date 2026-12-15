using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Architecture
{
    public class ManageWallTypesEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Manage Wall Types";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var units = WireUnits.Resolve(doc);
            var actions = DocumentationUtils.RequireArray(parameters, "actions");
            var results = DocumentationUtils.RunBatch(doc, "MCP: Manage Wall Types", actions,
                action => RunAction(doc, action as JObject ?? throw new ArgumentException("Each action must be an object."), units));
            return Ok($"Completed {results.Count(result => result.Value<bool>("success"))} of {results.Count} wall type actions.",
                new { results });
        }

        private static object RunAction(Document doc, JObject action, WireUnits units)
        {
            var operation = action.Value<string>("action")?.Trim().ToLowerInvariant();
            switch (operation)
            {
                case "list":
                {
                    var result = new JObject { ["wallTypes"] = new JArray(WallTypes(doc, action.Value<string>("nameContains")).Select(type => Describe(type, units))) };
                    if (units.IsImperial) result["units"] = units.WireUnit;
                    return result;
                }
                case "duplicate":
                    return Duplicate(doc, action, units);
                case "modify":
                    return Modify(doc, action, units);
                case "create":
                    return Create(doc, action, units);
                default:
                    throw new ArgumentException("'action' must be 'list', 'duplicate', 'modify', or 'create'.");
            }
        }

        private static object Duplicate(Document doc, JObject action, WireUnits units)
        {
            var source = FindType(doc, action, "sourceTypeId", "sourceName", "source");
            var created = (WallType)source.Duplicate(RequiredName(action, "newName"));
            var warnings = SetDimensions(created, action, units);
            return WithWarnings(new JObject { ["created"] = Describe(created, units) }, warnings, units);
        }

        private static object Modify(Document doc, JObject action, WireUnits units)
        {
            var type = FindType(doc, action, "typeId", "name", "wall type");
            var warnings = SetDimensions(type, action, units);
            return WithWarnings(new JObject { ["updated"] = Describe(type, units) }, warnings, units);
        }

        private static object Create(Document doc, JObject action, WireUnits units)
        {
            var source = WallTypes(doc, null).FirstOrDefault()
                         ?? throw new ArgumentException("The project has no wall type to duplicate.");
            var created = (WallType)source.Duplicate(RequiredName(action, "name"));
            var warnings = SetDimensions(created, action, units);
            return WithWarnings(new JObject { ["created"] = Describe(created, units) }, warnings, units);
        }

        private static WallType FindType(Document doc, JObject action, string idName, string nameName, string description)
        {
            var id = DocumentationUtils.ReadId(action, idName);
            var name = action.Value<string>(nameName);
            if (id == null && string.IsNullOrWhiteSpace(name))
                throw new ArgumentException($"Give '{idName}' or '{nameName}' to identify the {description}.");

            var types = WallTypes(doc, null).ToList();
            if (id != null)
                return types.FirstOrDefault(type => type.Id.GetValue() == id.Value)
                       ?? throw new ArgumentException($"{description} id {id.Value} is not a wall type.");

            return types.FirstOrDefault(type => string.Equals(type.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw new ArgumentException($"Wall type '{name}' not found.");
        }

        private static IEnumerable<WallType> WallTypes(Document doc, string nameContains)
        {
            var types = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>();
            if (!string.IsNullOrWhiteSpace(nameContains))
                types = types.Where(type => type.Name.IndexOf(nameContains.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            return types.OrderBy(type => type.Id.GetValue());
        }

        private static List<string> SetDimensions(WallType type, JObject action, WireUnits units)
        {
            var warnings = new List<string>();
            SetDimension(type, "Width", action.Value<double?>(units.Key("widthMm")), warnings, units);
            SetDimension(type, "Depth", action.Value<double?>(units.Key("depthMm")), warnings, units);
            return warnings;
        }

        private static void SetDimension(WallType type, string name, double? value, List<string> warnings, WireUnits units)
        {
            if (value == null)
                return;
            if (value <= 0)
                throw new ArgumentException($"'{units.Key(char.ToLowerInvariant(name[0]) + name.Substring(1) + "Mm")}' must be positive.");

            var parameter = type.Parameters.Cast<Parameter>().FirstOrDefault(candidate =>
                candidate.Definition.Name == name && candidate.StorageType == StorageType.Double);
            if (parameter == null)
            {
                warnings.Add($"Wall type '{type.Name}' has no writable double parameter named '{name}'.");
                return;
            }
            if (parameter.IsReadOnly)
            {
                warnings.Add($"Wall type parameter '{name}' is read-only.");
                return;
            }
            if (!parameter.Set(units.ToInternal(value.Value)))
                warnings.Add($"Could not set wall type parameter '{name}'.");
        }

        private static JObject Describe(WallType type, WireUnits units)
        {
            var depth = type.Parameters.Cast<Parameter>().FirstOrDefault(parameter =>
                parameter.Definition.Name == "Depth" && parameter.StorageType == StorageType.Double);
            var result = new JObject
            {
                ["id"] = type.Id.GetValue(),
                ["name"] = type.Name,
                [units.Key("widthMm")] = units.FromInternal(type.Width),
                [units.Key("depthMm")] = depth == null ? null : units.FromInternal(depth.AsDouble())
            };
            if (units.IsImperial) result["units"] = units.WireUnit;
            return result;
        }

        private static object WithWarnings(JObject result, List<string> warnings, WireUnits units)
        {
            if (warnings.Count > 0)
                result["warnings"] = new JArray(warnings);
            if (units.IsImperial) result["units"] = units.WireUnit;
            return result;
        }

        private static string RequiredName(JObject action, string name)
        {
            var value = action.Value<string>(name)?.Trim();
            if (string.IsNullOrEmpty(value))
                throw new ArgumentException($"'{name}' is required.");
            return value;
        }
    }
}
