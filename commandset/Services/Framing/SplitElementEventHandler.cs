using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RegisterGeometry;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Models.DataExtraction.Register;
using RevitMCPCommandSet.Services;
using RevitMCPCommandSet.Services.DataExtraction.Register;
using RevitMCPCommandSet.Services.DataExtraction.Register.Beam;
using RevitMCPCommandSet.Services.Modify;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Framing
{
    public class SplitElementEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Split Element";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var watch = Stopwatch.StartNew();
            var document = uiDoc.Document;
            var units = WireUnits.Resolve(document);
            var targets = parameters["targets"] as JObject ?? throw new ArgumentException("'targets' is required.");
            var mode = parameters.Value<string>("mode");
            if (mode != "fraction" && mode != "point" && mode != "support")
                throw new ArgumentException("'mode' must be fraction, point, or support.");
            var beams = Collect(document, targets);
            var skipped = new JArray();
            var planned = new List<SplitPlan>();
            foreach (var beam in beams)
            {
                if (beam.Location is not LocationCurve location || location.Curve == null)
                {
                    skipped.Add(Skipped(beam.Id, "Element has no location curve."));
                    continue;
                }
                var fraction = ResolveFraction(document, units, beam, location.Curve, mode, parameters);
                if (!IsValidFraction(fraction))
                {
                    skipped.Add(Skipped(beam.Id, "No split point falls inside the element curve."));
                    continue;
                }
                planned.Add(new SplitPlan(beam, fraction.Value, location.Curve.Length));
            }

            var split = new JArray();
            var dryRun = parameters.Value<bool?>("dryRun") ?? true;
            if (dryRun)
            {
                foreach (var plan in planned.OrderBy(item => item.Element.Id.GetValue())) split.Add(SplitResult(plan, units, null));
                return Ok($"Dry run: {planned.Count} element(s) would be split.", Response(beams.Count, split, skipped, watch.ElapsedMilliseconds, units));
            }

            using (var group = new TransactionGroup(document, "MCP: Split Elements"))
            {
                group.Start();
                foreach (var plan in planned.OrderBy(item => item.Element.Id.GetValue()))
                {
                    if (IsOwnedByOther(document, plan.Element.Id))
                    {
                        skipped.Add(Skipped(plan.Element.Id, "Element is owned by another user."));
                        continue;
                    }
                    using (var transaction = new Transaction(document, "MCP: Split Element"))
                    {
                        var options = transaction.GetFailureHandlingOptions();
                        options.SetFailuresPreprocessor(new BatchWriteFailuresPreprocessor());
                        options.SetClearAfterRollback(true);
                        transaction.SetFailureHandlingOptions(options);
                        transaction.Start();
                        try
                        {
                            var newId = plan.Element.Split(plan.Fraction);
                            if (transaction.Commit() != TransactionStatus.Committed)
                            {
                                skipped.Add(Skipped(plan.Element.Id, "Split transaction was not committed."));
                                continue;
                            }
                            split.Add(SplitResult(plan, units, newId));
                        }
                        catch (Exception ex)
                        {
                            if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                            skipped.Add(Skipped(plan.Element.Id, ex.Message));
                        }
                    }
                }
                group.Assimilate();
            }
            return Ok($"Split {split.Count} element(s).", Response(beams.Count, split, skipped, watch.ElapsedMilliseconds, units));
        }

        private static List<FamilyInstance> Collect(Document document, JObject targets)
        {
            var hasSelector = targets["elementIds"] is JArray ids && ids.Count > 0
                || targets["levels"] is JArray levels && levels.Count > 0
                || !string.IsNullOrWhiteSpace(targets.Value<string>("typeNameEquals"))
                || !string.IsNullOrWhiteSpace(targets.Value<string>("markStartsWith"));
            if (!hasSelector) throw new ArgumentException("targets requires elementIds, levels, typeNameEquals, or markStartsWith.");
            IEnumerable<Element> elements = targets["elementIds"] is JArray elementIds && elementIds.Count > 0
                ? elementIds.Select(token => document.GetElement(token.Value<long>().ToRevitElementId())).Where(element => element != null)
                : new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_StructuralFraming).WhereElementIsNotElementType().ToElements();
            var resolvedLevels = ModelSelectionUtils.SortedLevels(document);
            if (targets["levels"] is JArray levelTokens && levelTokens.Count > 0)
            {
                var wanted = new HashSet<long>(levelTokens.Select((token, index) => ModelSelectionUtils.ResolveLevel(resolvedLevels, token, $"targets.levels[{index}]").Id.GetValue()));
                elements = elements.Where(element => wanted.Contains(ModelSelectionUtils.GetLevelId(element).GetValue()));
            }
            var typeName = targets.Value<string>("typeNameEquals");
            if (!string.IsNullOrWhiteSpace(typeName)) elements = elements.Where(element => string.Equals(ModelSelectionUtils.TypeName(document, element), typeName, StringComparison.OrdinalIgnoreCase));
            var mark = targets.Value<string>("markStartsWith");
            if (!string.IsNullOrWhiteSpace(mark)) elements = elements.Where(element => ModelSelectionUtils.Mark(element).StartsWith(mark, StringComparison.Ordinal));
            return elements.OfType<FamilyInstance>().Where(IsSplittableFraming).OrderBy(element => element.Id.GetValue()).ToList();
        }

        private static bool IsSplittableFraming(FamilyInstance element)
        {
            return element.Category?.Id.GetValue() == (long)BuiltInCategory.OST_StructuralFraming
                && (element.StructuralType == StructuralType.Beam || element.StructuralType == StructuralType.Brace);
        }

        private static double? ResolveFraction(Document document, WireUnits units, FamilyInstance element, Curve curve, string mode, JObject parameters)
        {
            if (mode == "fraction")
            {
                var items = parameters["items"] as JArray;
                if (items != null && parameters["fraction"] != null) throw new ArgumentException("items and fraction are mutually exclusive.");
                var item = items?.Children<JObject>().FirstOrDefault(value => value.Value<long?>("elementId") == element.Id.GetValue());
                return item?.Value<double?>("fraction") ?? parameters.Value<double?>("fraction");
            }
            if (mode == "point")
            {
                var point = parameters["point"] as JObject ?? throw new ArgumentException("point is required for mode point.");
                var projected = curve.Project(new XYZ(units.ToInternal(point.Value<double>("x")), units.ToInternal(point.Value<double>("y")), units.ToInternal(point.Value<double>("z"))));
                if (projected == null || projected.Distance > 1.0 / DocumentationUtils.MmPerFoot) return null;
                return curve.ComputeNormalizedParameter(projected.Parameter);
            }
            var options = parameters["supportOptions"] as JObject;
            var minimumWidth = ToMillimetres(units, options?.Value<double?>("minSupportWidth") ?? 50.0);
            var margin = ToMillimetres(units, options?.Value<double?>("excludeInteriorMargin") ?? 50.0);
            var resolver = new BeamSupportResolver(new ToleranceSettings(0.5, 5, 10, 500, 1), SupportCandidateRanker.DefaultPrecedence());
            GetBeamRegisterDataEventHandler.BuildSupportCandidateIndex(document, new HostScopeResolver(document, string.Empty), false, resolver, new List<WarningEntry>());
            var stations = resolver.FindInteriorStations(curve.GetEndPoint(0), curve.GetEndPoint(1), minimumWidth, margin, element.Id.GetValue());
            var lengthMm = curve.Length * DocumentationUtils.MmPerFoot;
            return SplitFractionCalculator.InteriorFractions(stations, lengthMm, margin).OrderBy(value => Math.Abs(value - 0.5)).ThenBy(value => value).FirstOrDefault();
        }

        private static double ToMillimetres(WireUnits units, double value) => units.IsImperial ? units.ToInternal(value) * DocumentationUtils.MmPerFoot : value;

        private static double FromInternal(WireUnits units, double value) => units.IsImperial ? value : value * DocumentationUtils.MmPerFoot;

        private static bool IsValidFraction(double? fraction) => fraction.HasValue && fraction.Value > 0.0 && fraction.Value < 1.0;
        private static bool IsOwnedByOther(Document document, ElementId id) => document.IsWorkshared && WorksharingUtils.GetCheckoutStatus(document, id) == CheckoutStatus.OwnedByOtherUser;
        private static JObject Skipped(ElementId id, string reason) => new JObject { ["id"] = id.GetValue(), ["reason"] = reason };
        private static JObject SplitResult(SplitPlan plan, WireUnits units, ElementId newId)
        {
            var result = new JObject
            {
                ["originalId"] = plan.Element.Id.GetValue(),
                ["newIds"] = newId == null ? new JArray() : new JArray(plan.Element.Id.GetValue(), newId.GetValue()),
                [units.Key("lengthsMm")] = new JArray(FromInternal(units, plan.LengthFeet * plan.Fraction), FromInternal(units, plan.LengthFeet * (1 - plan.Fraction)))
            };
            if (units.IsImperial)
                result["units"] = "ft";
            if (newId == null) result["fraction"] = plan.Fraction;
            return result;
        }
        private static JObject Response(int matched, JArray split, JArray skipped, long durationMs, WireUnits units)
        {
            var result = new JObject { ["success"] = true, ["matched"] = matched, ["split"] = split, ["skipped"] = skipped, ["durationMs"] = durationMs };
            if (units.IsImperial)
                result["units"] = "ft";
            return result;
        }

        private sealed class SplitPlan
        {
            public SplitPlan(FamilyInstance element, double fraction, double lengthFeet) { Element = element; Fraction = fraction; LengthFeet = lengthFeet; }
            public FamilyInstance Element { get; }
            public double Fraction { get; }
            public double LengthFeet { get; }
        }
    }
}
