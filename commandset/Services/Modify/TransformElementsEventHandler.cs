using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Modify
{
    public class TransformElementsEventHandler : JsonParameterEventHandler
    {
        private const double FeetPerMm = 1.0 / 304.8;
        private const int SampleLimit = 20;

        public override string GetName() => "Transform Elements";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var watch = Stopwatch.StartNew();
            var doc = uiDoc.Document;
            var targets = parameters["targets"] as JObject ?? throw new ArgumentException("'targets' is required.");
            var action = parameters.Value<string>("action");
            if (action != "move" && action != "rotate" && action != "copy")
                throw new ArgumentException("'action' must be move, rotate, or copy.");

            var elements = Collect(doc, targets);
            var failed = new JArray();
            var eligible = new List<Element>();
            foreach (var element in elements)
            {
                if (element.GroupId != null && element.GroupId != ElementId.InvalidElementId)
                    failed.Add(Failure(element.Id, "Element is a group member; transform the group instead."));
                else
                    eligible.Add(element);
            }

            // Translations and the rotation centre follow the wire unit (mm metric, decimal feet imperial).
            var transform = ReadTransform(WireUnits.Resolve(doc), action, parameters);
            var dryRun = parameters.Value<bool?>("dryRun") ?? true;
            var samples = new JArray();
            if (dryRun)
            {
                foreach (var element in eligible.Take(SampleLimit))
                    samples.Add(Sample(element, action, transform, null));
                return Ok($"Dry run: {eligible.Count} element(s) would be transformed.",
                    Response(elements.Count, 0, failed, samples, watch.ElapsedMilliseconds));
            }

            var applied = 0;
            using (var group = new TransactionGroup(doc, "MCP: Transform Elements"))
            {
                group.Start();
                foreach (var element in eligible)
                {
                    if (IsOwnedByOther(doc, element.Id))
                    {
                        failed.Add(Failure(element.Id, "Element is owned by another user."));
                        continue;
                    }

                    using (var transaction = new Transaction(doc, "MCP: Transform Element"))
                    {
                        var options = transaction.GetFailureHandlingOptions();
                        options.SetFailuresPreprocessor(new BatchWriteFailuresPreprocessor());
                        options.SetClearAfterRollback(true);
                        transaction.SetFailureHandlingOptions(options);
                        transaction.Start();
                        try
                        {
                            var copies = Apply(doc, element, action, transform);
                            if (transaction.Commit() != TransactionStatus.Committed)
                            {
                                failed.Add(Failure(element.Id, "Transform transaction was not committed."));
                                continue;
                            }
                            applied++;
                            if (samples.Count < SampleLimit) samples.Add(Sample(element, action, transform, copies));
                        }
                        catch (Exception ex)
                        {
                            if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                            failed.Add(Failure(element.Id, ex.Message));
                        }
                    }
                }
                group.Assimilate();
            }

            return Ok($"Transformed {applied} of {elements.Count} matched element(s).",
                Response(elements.Count, applied, failed, samples, watch.ElapsedMilliseconds));
        }

        private static List<Element> Collect(Document doc, JObject targets)
        {
            var hasSelector = targets["elementIds"] is JArray ids && ids.Count > 0
                || targets["categories"] is JArray categories && categories.Count > 0
                || targets["levels"] is JArray levels && levels.Count > 0
                || !string.IsNullOrWhiteSpace(targets.Value<string>("typeNameEquals"));
            if (!hasSelector) throw new ArgumentException("targets requires elementIds, categories, levels, or typeNameEquals.");

            IEnumerable<Element> result;
            if (targets["elementIds"] is JArray elementIds && elementIds.Count > 0)
            {
                result = elementIds.Select(token => doc.GetElement(token.Value<long>().ToRevitElementId()))
                    .Where(element => element != null);
            }
            else
            {
                result = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements();
            }

            if (targets["categories"] is JArray categoryTokens && categoryTokens.Count > 0)
            {
                var categoryIds = new HashSet<long>();
                foreach (var token in categoryTokens)
                {
                    var name = token.Value<string>();
                    var category = DocumentationUtils.ResolveCategory(doc, name);
                    if (category == null) throw new ArgumentException($"Unknown category '{name}'.");
                    categoryIds.Add(category.Id.GetValue());
                }
                result = result.Where(element => element.Category != null && categoryIds.Contains(element.Category.Id.GetValue()));
            }

            if (targets["levels"] is JArray levelTokens && levelTokens.Count > 0)
            {
                var resolvedLevels = ModelSelectionUtils.SortedLevels(doc);
                var levelIds = new HashSet<long>(levelTokens.Select((token, index) =>
                    ModelSelectionUtils.ResolveLevel(resolvedLevels, token, $"targets.levels[{index}]").Id.GetValue()));
                result = result.Where(element => levelIds.Contains(ModelSelectionUtils.GetLevelId(element).GetValue()));
            }

            var typeName = targets.Value<string>("typeNameEquals");
            if (!string.IsNullOrWhiteSpace(typeName))
                result = result.Where(element => string.Equals(ModelSelectionUtils.TypeName(doc, element), typeName, StringComparison.OrdinalIgnoreCase));

            return result.Where(element => element.Category != null).GroupBy(element => element.Id.GetValue())
                .Select(group => group.First()).OrderBy(element => element.Id.GetValue()).ToList();
        }

        private static TransformPlan ReadTransform(WireUnits units, string action, JObject parameters)
        {
            var plan = new TransformPlan { TranslateZWithLevel = parameters.Value<bool?>("translateZWithLevel") ?? false };
            if (action == "move" || action == "copy")
            {
                if (parameters["delta"] is JObject delta) plan.Delta = Vector(units, delta, "delta");
                if (action == "copy" && parameters["steps"] is JArray steps)
                {
                    if (steps.Count == 0) throw new ArgumentException("'steps' must not be empty.");
                    plan.Steps = steps.Select((token, index) => Vector(units, token as JObject, $"steps[{index}]")).ToList();
                }
                if (action == "move" && parameters["delta"] == null) throw new ArgumentException("'delta' is required for move.");
                if (action == "copy" && plan.Steps == null && parameters["delta"] == null) throw new ArgumentException("Give 'delta' or 'steps' for copy.");
            }
            else
            {
                plan.Angle = (parameters.Value<double?>("angle") ?? throw new ArgumentException("'angle' is required for rotate.")) * Math.PI / 180.0;
                if (parameters["about"] is JObject about)
                    plan.About = new XYZ(units.ToInternal(about.Value<double>("x")), units.ToInternal(about.Value<double>("y")), 0);
            }
            return plan;
        }

        private static XYZ Vector(WireUnits units, JObject value, string field)
        {
            if (value == null) throw new ArgumentException($"'{field}' must be an object with x, y, and z in {units.WireUnit}.");
            return new XYZ(units.ToInternal(value.Value<double?>("x") ?? 0), units.ToInternal(value.Value<double?>("y") ?? 0),
                units.ToInternal(value.Value<double?>("z") ?? 0));
        }

        private static List<long> Apply(Document doc, Element element, string action, TransformPlan plan)
        {
            if (action == "move")
            {
                if (plan.TranslateZWithLevel && Math.Abs(plan.Delta.Z) > 1e-9 && TranslateLevelConstraint(doc, element, plan.Delta.Z))
                {
                    ElementTransformUtils.MoveElement(doc, element.Id, new XYZ(plan.Delta.X, plan.Delta.Y, 0));
                    return null;
                }
                ElementTransformUtils.MoveElement(doc, element.Id, plan.Delta);
                return null;
            }
            if (action == "rotate")
            {
                var center = plan.About ?? Center(element);
                ElementTransformUtils.RotateElement(doc, element.Id, Line.CreateBound(center, center + XYZ.BasisZ), plan.Angle);
                return null;
            }
            var offsets = plan.Steps ?? new List<XYZ> { plan.Delta };
            var copyIds = new List<long>();
            foreach (var offset in offsets)
                copyIds.AddRange(ElementTransformUtils.CopyElement(doc, element.Id, offset).Select(id => id.GetValue()));
            return copyIds;
        }

        private static XYZ Center(Element element)
        {
            var box = element.get_BoundingBox(null) ?? throw new InvalidOperationException("Element has no bounding box for rotation center.");
            return (box.Min + box.Max) * 0.5;
        }

        private static bool TranslateLevelConstraint(Document doc, Element element, double deltaZ)
        {
            var current = ModelSelectionUtils.GetLevelId(element);
            var level = doc.GetElement(current) as Level;
            if (level == null) return false;
            var next = ModelSelectionUtils.SortedLevels(doc).FirstOrDefault(candidate =>
                Math.Abs(candidate.Elevation - (level.Elevation + deltaZ)) < ModelSelectionUtils.LevelTolerance);
            if (next == null) return false;
            foreach (var bip in new[] { BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.LEVEL_PARAM })
            {
                var parameter = element.get_Parameter(bip);
                if (parameter != null && !parameter.IsReadOnly && parameter.StorageType == StorageType.ElementId)
                {
                    parameter.Set(next.Id);
                    return true;
                }
            }
            return false;
        }

        private static bool IsOwnedByOther(Document doc, ElementId id) => doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, id) == CheckoutStatus.OwnedByOtherUser;
        private static JObject Failure(ElementId id, string reason) => new JObject { ["id"] = id.GetValue(), ["reason"] = reason };
        private static JObject Response(int matched, int applied, JArray failed, JArray samples, long durationMs) => new JObject { ["success"] = failed.Count == 0, ["matched"] = matched, ["applied"] = applied, ["failed"] = failed, ["durationMs"] = durationMs, ["samples"] = samples };
        private static JObject Sample(Element element, string action, TransformPlan plan, List<long> copyIds)
        {
            var sample = new JObject { ["id"] = element.Id.GetValue(), ["action"] = action };
            if (copyIds != null) sample["copyIds"] = new JArray(copyIds);
            return sample;
        }

        private sealed class TransformPlan
        {
            public XYZ Delta { get; set; }
            public List<XYZ> Steps { get; set; }
            public double Angle { get; set; }
            public XYZ About { get; set; }
            public bool TranslateZWithLevel { get; set; }
        }
    }
}
