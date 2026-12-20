using System.Globalization;
using System.IO;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Families
{
    /// <summary>
    ///     edit_family: resolves a loaded family and reports the family / type
    ///     parameter edits that would be applied to it (dry run). The live write
    ///     path is not enabled: EditFamily changes the active document inside an
    ///     external event, and that behaviour has not been proven in the host, so
    ///     a write request is refused instead of risking a half-applied family
    ///     edit. No transaction is started and the family document is closed
    ///     without saving.
    /// </summary>
    public class EditFamilyEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Edit Family";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var hostDocument = uiDoc.Document;
            if (hostDocument.IsFamilyDocument)
                return Fail("edit_family must be run from a project document that contains the target family.");
            if (hostDocument.IsModifiable)
                return Fail("The project document has an open transaction; families cannot be edited now.");

            var family = ResolveFamily(hostDocument, parameters["target"] as JObject
                ?? throw new ArgumentException("'target' is required."));
            if (family.IsInPlace || !family.IsEditable)
                return Fail($"Family '{family.Name}' is not editable.");

            var edits = parameters["edits"] as JArray ?? new JArray();
            var saveAs = PlanSaveAs(parameters["saveAs"] as JObject);
            if (edits.Count == 0 && saveAs == null)
                return Fail("Give at least one edit or saveAs.");

            var reloadDocument = ResolveReloadDocument(hostDocument, parameters["reloadInto"] as JObject);
            // Length values follow the project's wire unit (mm metric, decimal feet imperial).
            var units = WireUnits.Resolve(hostDocument);

            var planned = new JArray();
            var failed = new JArray();
            Document familyDocument = null;
            try
            {
                familyDocument = hostDocument.EditFamily(family);
                var manager = familyDocument.FamilyManager;
                foreach (var edit in edits)
                {
                    var editObject = edit as JObject;
                    try
                    {
                        planned.Add(PlanEdit(units, manager, editObject ?? throw new ArgumentException("Each edit must be an object.")));
                    }
                    catch (Exception ex)
                    {
                        failed.Add(new JObject
                        {
                            ["parameter"] = editObject?.Value<string>("parameter"),
                            ["reason"] = ex.Message
                        });
                    }
                }
            }
            finally
            {
                familyDocument?.Close(false);
            }

            var dryRun = parameters.Value<bool?>("dryRun") ?? true;
            var response = new JObject
            {
                ["dryRun"] = dryRun,
                ["writeSupported"] = false,
                ["familyName"] = family.Name,
                ["familyId"] = family.Id.GetValue(),
                ["edits"] = planned,
                ["failed"] = failed,
                ["reloaded"] = false
            };
            if (saveAs != null) response["saveAs"] = saveAs;
            if (reloadDocument != null) response["reloadInto"] = reloadDocument.Title;
            if (units.IsImperial) response["units"] = "ft";

            const string limitation =
                "Live family editing is not enabled: EditFamily, SaveAs and LoadFamily have not been verified in the external-event host path.";
            if (!dryRun)
                return new AIResult<object>
                {
                    Success = false,
                    Message = limitation + " Nothing was changed; the planned edits are in 'edits'.",
                    Response = response
                };
            return Ok($"Dry run: {planned.Count} edit(s) planned for '{family.Name}'. {limitation}", response);
        }

        // ---------------------------------------------------------------- target

        private static Family ResolveFamily(Document document, JObject target)
        {
            var nameOrId = target["familyNameOrId"];
            var instanceId = DocumentationUtils.ReadId(target, "instanceElementId");
            if ((nameOrId == null || nameOrId.Type == JTokenType.Null) && instanceId == null)
                throw new ArgumentException("Give target.familyNameOrId or target.instanceElementId.");

            Family byNameOrId = null;
            if (nameOrId != null && nameOrId.Type != JTokenType.Null)
            {
                if (nameOrId.Type == JTokenType.Integer)
                {
                    byNameOrId = document.GetElement(nameOrId.Value<long>().ToRevitElementId()) as Family;
                    if (byNameOrId == null)
                        throw new ArgumentException($"No loaded family has id {nameOrId.Value<long>()}.");
                }
                else
                {
                    var text = nameOrId.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(text))
                        throw new ArgumentException("target.familyNameOrId cannot be empty.");
                    byNameOrId = long.TryParse(text, out var parsed)
                        ? document.GetElement(parsed.ToRevitElementId()) as Family
                        : new FilteredElementCollector(document).OfClass(typeof(Family)).Cast<Family>()
                            .FirstOrDefault(f => string.Equals(f.Name, text, StringComparison.OrdinalIgnoreCase));
                    if (byNameOrId == null)
                        throw new ArgumentException($"No loaded family matches '{text}'.");
                }
            }

            Family byInstance = null;
            if (instanceId != null)
            {
                var instance = document.GetElement(instanceId.Value.ToRevitElementId()) as FamilyInstance
                    ?? throw new ArgumentException($"instanceElementId {instanceId.Value} is not a family instance.");
                byInstance = instance.Symbol?.Family
                    ?? throw new ArgumentException($"instanceElementId {instanceId.Value} has no family symbol.");
            }

            if (byNameOrId != null && byInstance != null && byNameOrId.Id.GetValue() != byInstance.Id.GetValue())
                throw new ArgumentException(
                    $"target.familyNameOrId and target.instanceElementId resolve to different families ('{byNameOrId.Name}' vs '{byInstance.Name}').");
            return byNameOrId ?? byInstance;
        }

        private static Document ResolveReloadDocument(Document current, JObject reloadInto)
        {
            if (reloadInto == null) return current;
            var name = reloadInto.Value<string>("document")?.Trim();
            if (string.IsNullOrWhiteSpace(name)) return current;
            var matches = current.Application.Documents.Cast<Document>()
                .Where(d => d.Title.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count != 1)
                throw new ArgumentException(matches.Count == 0
                    ? $"No open document matches reloadInto.document '{name}'."
                    : $"reloadInto.document '{name}' is ambiguous: {string.Join(", ", matches.Select(d => d.Title))}.");
            if (matches[0].IsFamilyDocument)
                throw new ArgumentException("reloadInto.document must be a project document.");
            return matches[0];
        }

        private static JObject PlanSaveAs(JObject saveAs)
        {
            if (saveAs == null) return null;
            var path = saveAs.Value<string>("path")?.Trim();
            var name = saveAs.Value<string>("name")?.Trim();
            if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("saveAs requires path and/or name.");
            if (!string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path))
                throw new ArgumentException("saveAs.path must be an absolute path.");
            if (!string.IsNullOrWhiteSpace(name) &&
                (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(new[] { '\\', '/' }) >= 0))
                throw new ArgumentException("saveAs.name must be a file name, not a path.");
            return new JObject { ["path"] = path, ["name"] = name };
        }

        // ---------------------------------------------------------------- edits

        private static JObject PlanEdit(WireUnits units, FamilyManager manager, JObject edit)
        {
            var parameterName = edit.Value<string>("parameter")?.Trim();
            if (string.IsNullOrWhiteSpace(parameterName))
                throw new ArgumentException("Each edit requires parameter.");
            var kind = edit.Value<string>("kind")?.Trim().ToLowerInvariant();
            if (kind != "formula" && kind != "set")
                throw new ArgumentException($"Edit '{parameterName}' kind must be 'formula' or 'set'.");
            if (edit["value"] == null || edit["value"].Type == JTokenType.Null)
                throw new ArgumentException($"Edit '{parameterName}' requires value.");

            var parameter = FindParameter(manager, parameterName)
                ?? throw new ArgumentException($"Family parameter '{parameterName}' was not found.");
            var scope = parameter.IsInstance ? "instance" : "type";

            if (kind == "formula")
            {
                if (edit["value"].Type != JTokenType.String)
                    throw new ArgumentException($"Formula '{parameterName}' value must be a string.");
                var formula = edit["value"].Value<string>();
                if (!parameter.CanAssignFormula)
                    throw new ArgumentException($"Parameter '{parameterName}' cannot take a formula.");
                return new JObject
                {
                    ["parameter"] = parameter.Definition.Name,
                    ["kind"] = kind,
                    ["scope"] = scope,
                    ["before"] = string.IsNullOrEmpty(parameter.Formula) ? JValue.CreateNull() : JToken.FromObject(parameter.Formula),
                    ["after"] = formula,
                    ["writable"] = true,
                    ["planned"] = true
                };
            }

            if (parameter.IsReadOnly)
                throw new ArgumentException($"Parameter '{parameterName}' is read-only.");
            if (parameter.IsDeterminedByFormula)
                throw new ArgumentException($"Parameter '{parameterName}' is driven by a formula; set the formula instead of a value.");

            var current = ReadCurrentValue(units, manager, parameter);
            var value = edit["value"];
            var planned = PlanValue(units, parameter, value);
            return new JObject
            {
                ["parameter"] = parameter.Definition.Name,
                ["kind"] = kind,
                ["scope"] = scope,
                ["before"] = current == null ? JValue.CreateNull() : JToken.FromObject(current),
                ["after"] = planned,
                ["writable"] = true,
                ["planned"] = true
            };
        }

        /// <summary>Family parameters by name; the scan keeps the lookup working on Revit 2020, which has no FamilyManager.get_Parameter.</summary>
        private static FamilyParameter FindParameter(FamilyManager manager, string name)
        {
            var parameters = manager.Parameters.Cast<FamilyParameter>()
                .Where(p => p.Definition != null)
                .ToList();
            return parameters.FirstOrDefault(p => string.Equals(p.Definition.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? parameters.FirstOrDefault(p => p.Definition.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static object ReadCurrentValue(WireUnits units, FamilyManager manager, FamilyParameter parameter)
        {
            var type = manager.CurrentType;
            if (type == null || !type.HasValue(parameter)) return null;
            switch (parameter.StorageType)
            {
                case StorageType.Double: return units.IsImperial ? type.AsDouble(parameter) : type.AsDouble(parameter) * 304.8;
                case StorageType.Integer: return type.AsInteger(parameter);
                case StorageType.String: return type.AsString(parameter);
                case StorageType.ElementId: return type.AsElementId(parameter)?.GetValue();
                default: return null;
            }
        }

        /// <summary>The value the parameter would hold; lengths are in the wire unit (mm or ft) and internal feet in Revit.</summary>
        private static JToken PlanValue(WireUnits units, FamilyParameter parameter, JToken value)
        {
            var text = value.Type == JTokenType.String ? value.Value<string>() : value.ToString();
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return JToken.FromObject(text);

                case StorageType.Integer:
                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
                        return new JValue(integer);
                    if (bool.TryParse(text, out var flag))
                        return new JValue(flag ? 1 : 0);
                    throw new ArgumentException($"Parameter '{parameter.Definition.Name}' expects an integer value.");

                case StorageType.Double:
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                        throw new ArgumentException($"Parameter '{parameter.Definition.Name}' expects a number.");
                    return IsLength(parameter)
                        ? new JObject { [units.WireUnit] = number, ["internalFeet"] = units.ToInternal(number) }
                        : new JValue(number);

                case StorageType.ElementId:
                    if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                        throw new ArgumentException($"Parameter '{parameter.Definition.Name}' expects an element id.");
                    return new JValue(id);

                default:
                    throw new ArgumentException($"Parameter '{parameter.Definition.Name}' has an unsupported storage type.");
            }
        }

        private static bool IsLength(FamilyParameter parameter)
        {
#if REVIT2022_OR_GREATER
            return parameter.Definition.GetDataType() == SpecTypeId.Length;
#else
            return parameter.Definition.ParameterType == ParameterType.Length;
#endif
        }
    }
}
