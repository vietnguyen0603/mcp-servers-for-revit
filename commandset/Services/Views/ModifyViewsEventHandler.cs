using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Services.Modify;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Views
{
    public class ModifyViewsEventHandler : JsonParameterEventHandler
    {
        private static readonly BuiltInParameter[] LevelParameters =
        {
            BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.WALL_BASE_CONSTRAINT,
            BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM,
            BuiltInParameter.LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM
        };

        private static readonly string[] DefaultSkippedParameters =
        {
            "ELEM_FAMILY_PARAM", "ELEM_TYPE_PARAM", "SYMBOL_ID_PARAM", "INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM",
            "STRUCTURAL_BEAM_END0_ELEVATION", "STRUCTURAL_BEAM_END1_ELEVATION", "IFC_GUID"
        };

        public override string GetName() => "Modify Views";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var watch = Stopwatch.StartNew();
            var hasOperation = parameters["views"] != null || parameters["rename"] != null || parameters["setParameters"] != null
                || parameters["levelMigration"] != null || parameters.Value<bool?>("scheduleAudit") == true;
            if (!hasOperation) throw new ArgumentException("Give views, rename, setParameters, levelMigration, or scheduleAudit.");

            var doc = uiDoc.Document;
            var dryRun = parameters.Value<bool?>("dryRun") ?? true;
            var renamed = new JArray();
            var parametersSet = new JArray();
            var failed = new JArray();
            var scheduleWarnings = new JArray();
            var modelMoved = new JArray();
            var modelSkipped = new JArray();
            var recreated = new JArray();
            var deleted = new JArray();
            var selectedViews = parameters["views"] is JObject selector
                ? new HashSet<long>(SelectViews(doc, selector).Select(view => view.Id.GetValue()))
                : null;
            var migration = parameters["levelMigration"] as JObject;
            Level from = null;
            Level to = null;
            if (migration != null)
            {
                var levels = ModelSelectionUtils.SortedLevels(doc);
                from = ModelSelectionUtils.ResolveLevel(levels, migration["from"], "levelMigration.from");
                to = ModelSelectionUtils.ResolveLevel(levels, migration["to"], "levelMigration.to");
                if (from.Id == to.Id) throw new ArgumentException("levelMigration.from and to must be different levels.");
                AuditSchedules(doc, from, scheduleWarnings);
            }
            else if (parameters.Value<bool?>("scheduleAudit") == true)
            {
                throw new ArgumentException("scheduleAudit requires levelMigration.from.");
            }

            if (dryRun)
            {
                foreach (var item in parameters["rename"] as JArray ?? new JArray()) PreviewRename(doc, item as JObject, renamed, failed);
                foreach (var item in parameters["setParameters"] as JArray ?? new JArray()) PreviewParameter(doc, item as JObject, parametersSet, failed);
                if (migration != null) PreviewMigration(doc, from, migration, selectedViews, modelMoved, modelSkipped, recreated);
                return Ok("Dry run completed; no views or elements were modified.", BuildResult(renamed, parametersSet, modelMoved, modelSkipped, recreated, deleted, scheduleWarnings, failed, watch.ElapsedMilliseconds));
            }

            using (var group = new TransactionGroup(doc, "MCP: Modify Views"))
            {
                group.Start();
                foreach (var item in parameters["rename"] as JArray ?? new JArray())
                    Write(doc, "Rename View", item as JObject, failed, () => Rename(doc, item as JObject, renamed));
                foreach (var item in parameters["setParameters"] as JArray ?? new JArray())
                    Write(doc, "Set View Parameters", item as JObject, failed, () => SetParameters(doc, item as JObject, parametersSet));
                if (migration != null)
                {
                    var scope = (migration.Value<string>("scope") ?? "both").ToLowerInvariant();
                    if (scope != "model" && scope != "views" && scope != "both") throw new ArgumentException("levelMigration.scope must be model, views, or both.");
                    if (scope == "model" || scope == "both") MigrateModel(doc, from, to, migration, modelMoved, modelSkipped, failed);
                    if (scope == "views" || scope == "both") MigrateViews(doc, uiDoc, from, to, migration, selectedViews, recreated, deleted, failed);
                }
                group.Assimilate();
            }
            return Ok("View maintenance completed.", BuildResult(renamed, parametersSet, modelMoved, modelSkipped, recreated, deleted, scheduleWarnings, failed, watch.ElapsedMilliseconds));
        }

        private static JObject BuildResult(JArray renamed, JArray parametersSet, JArray moved, JArray skipped, JArray recreated, JArray deleted, JArray schedules, JArray failed, long durationMs) => new JObject
        {
            ["success"] = failed.Count == 0, ["renamed"] = renamed, ["parametersSet"] = parametersSet,
            ["migrated"] = new JObject { ["model"] = new JObject { ["moved"] = moved, ["skipped"] = skipped }, ["views"] = new JObject { ["recreated"] = recreated, ["deleted"] = deleted } },
            ["scheduleWarnings"] = schedules, ["failed"] = failed, ["durationMs"] = durationMs
        };

        private static List<View> SelectViews(Document doc, JObject selector)
        {
            IEnumerable<View> views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate);
            if (selector == null) return views.OrderBy(v => v.Id.GetValue()).ToList();
            if (selector["ids"] is JArray ids && ids.Count > 0)
            {
                var set = new HashSet<long>(ids.Select(i => i.Value<long>()));
                views = views.Where(v => set.Contains(v.Id.GetValue()));
            }
            var contains = selector.Value<string>("nameContains");
            if (!string.IsNullOrWhiteSpace(contains)) views = views.Where(v => v.Name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0);
            var type = selector.Value<string>("type");
            if (!string.IsNullOrWhiteSpace(type)) views = views.Where(v => string.Equals(v.ViewType.ToString(), type, StringComparison.OrdinalIgnoreCase));
            return views.OrderBy(v => v.Id.GetValue()).ToList();
        }

        private static void PreviewRename(Document doc, JObject item, JArray output, JArray failed)
        {
            try { var view = View(doc, item); output.Add(new JObject { ["viewId"] = view.Id.GetValue(), ["name"] = item.Value<string>("name"), ["dryRun"] = true }); }
            catch (Exception ex) { failed.Add(Failure(item, ex)); }
        }

        private static void PreviewParameter(Document doc, JObject item, JArray output, JArray failed)
        {
            try { var view = View(doc, item); output.Add(new JObject { ["viewId"] = view.Id.GetValue(), ["values"] = item["values"], ["dryRun"] = true }); }
            catch (Exception ex) { failed.Add(Failure(item, ex)); }
        }

        private static void Rename(Document doc, JObject item, JArray output)
        {
            var view = View(doc, item); var name = item.Value<string>("name");
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("rename.name is required.");
            view.Name = name.Trim(); output.Add(new JObject { ["viewId"] = view.Id.GetValue(), ["name"] = view.Name });
        }

        private static void SetParameters(Document doc, JObject item, JArray output)
        {
            var view = View(doc, item); var values = item["values"] as JObject ?? throw new ArgumentException("setParameters.values is required.");
            var set = new JArray();
            foreach (var value in values.Properties())
            {
                var error = DocumentationUtils.SetParameterValue(view, value.Name, value.Value);
                if (error != null) throw new InvalidOperationException(error);
                set.Add(value.Name);
            }
            output.Add(new JObject { ["viewId"] = view.Id.GetValue(), ["parameters"] = set });
        }

        private static View View(Document doc, JObject item)
        {
            var id = item?.Value<long?>("viewId") ?? throw new ArgumentException("viewId is required.");
            return doc.GetElement(id.ToRevitElementId()) as View ?? throw new ArgumentException($"View {id} was not found.");
        }

        private static void MigrateModel(Document doc, Level from, Level to, JObject migration, JArray moved, JArray skipped, JArray failed)
        {
            var skip = new HashSet<string>(DefaultSkippedParameters, StringComparer.OrdinalIgnoreCase);
            if (migration["skipParameterBuiltIns"] is JArray extra) foreach (var token in extra) skip.Add(token.Value<string>());
            var delta = to.Elevation - from.Elevation;
            var candidates = new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements()
                .Where(e => !e.ViewSpecific && e.Category != null && ModelSelectionUtils.GetLevelId(e).GetValue() == from.Id.GetValue()).OrderBy(e => e.Id.GetValue()).ToList();
            foreach (var element in candidates)
            {
                if (element.GroupId != null && element.GroupId != ElementId.InvalidElementId) { skipped.Add(new JObject { ["id"] = element.Id.GetValue(), ["reason"] = "Element is a group member." }); continue; }
                Write(doc, "Migrate Element Level", new JObject { ["id"] = element.Id.GetValue() }, failed, () =>
                {
                    var parameter = LevelParameters.Select(p => new { p, value = element.get_Parameter(p) }).FirstOrDefault(x => x.value != null && !x.value.IsReadOnly && x.value.StorageType == StorageType.ElementId && !skip.Contains(x.p.ToString()));
                    if (parameter == null) { skipped.Add(new JObject { ["id"] = element.Id.GetValue(), ["reason"] = "No writable level constraint." }); return; }
                    var before = Signature(element); parameter.value.Set(to.Id); ElementTransformUtils.MoveElement(doc, element.Id, new XYZ(0, 0, delta)); doc.Regenerate();
                    moved.Add(new JObject { ["id"] = element.Id.GetValue(), ["before"] = before, ["after"] = Signature(element) });
                });
            }
        }

        private static void MigrateViews(Document doc, UIDocument uiDoc, Level from, Level to, JObject migration, HashSet<long> selectedViews, JArray recreated, JArray deleted, JArray failed)
        {
            var sources = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v => !v.IsTemplate && v.GenLevel != null && v.GenLevel.Id == from.Id && (selectedViews == null || selectedViews.Contains(v.Id.GetValue()))).OrderBy(v => v.Id.GetValue()).ToList();
            foreach (var source in sources)
            {
                Write(doc, "Recreate Plan View", new JObject { ["id"] = source.Id.GetValue() }, failed, () =>
                {
                    var type = doc.GetElement(source.GetTypeId()) as ViewFamilyType;
                    if (type == null) throw new InvalidOperationException("Plan view has no view family type.");
                    var target = ViewPlan.Create(doc, type.Id, to.Id);
                    target.Name = UniqueViewName(doc, source.Name + " (migrated)");
                    CopyRange(source, target, from.Id, to.Id);
                    if (source.ViewTemplateId != ElementId.InvalidElementId) target.ViewTemplateId = source.ViewTemplateId;
                    var annotations = new FilteredElementCollector(doc).WherePasses(new ElementOwnerViewFilter(source.Id)).WhereElementIsNotElementType().ToElementIds();
                    if (annotations.Count > 0) ElementTransformUtils.CopyElements(source, annotations, target, Transform.Identity, new CopyPasteOptions());
                    recreated.Add(new JObject { ["oldId"] = source.Id.GetValue(), ["newId"] = target.Id.GetValue() });
                    if (migration.Value<bool?>("removeSourceViews") == true)
                    {
                        if (uiDoc.ActiveView.Id == source.Id) throw new InvalidOperationException("Cannot delete the active source view.");
                        doc.Delete(source.Id); deleted.Add(source.Id.GetValue());
                    }
                });
            }
        }

        private static void CopyRange(ViewPlan source, ViewPlan target, ElementId from, ElementId to)
        {
            var range = source.GetViewRange();
            foreach (PlanViewPlane plane in Enum.GetValues(typeof(PlanViewPlane)))
                if (range.GetLevelId(plane) == from) range.SetLevelId(plane, to);
            target.SetViewRange(range);
        }

        private static void PreviewMigration(Document doc, Level from, JObject migration, HashSet<long> selectedViews, JArray moved, JArray skipped, JArray recreated)
        {
            var scope = (migration.Value<string>("scope") ?? "both").ToLowerInvariant();
            if (scope == "model" || scope == "both") foreach (var element in new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements().Where(e => !e.ViewSpecific && ModelSelectionUtils.GetLevelId(e).GetValue() == from.Id.GetValue()).OrderBy(e => e.Id.GetValue())) moved.Add(new JObject { ["id"] = element.Id.GetValue(), ["dryRun"] = true });
            if (scope == "views" || scope == "both") foreach (var view in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(v => !v.IsTemplate && v.GenLevel != null && v.GenLevel.Id == from.Id && (selectedViews == null || selectedViews.Contains(v.Id.GetValue())))) recreated.Add(new JObject { ["oldId"] = view.Id.GetValue(), ["dryRun"] = true });
        }

        private static void AuditSchedules(Document doc, Level from, JArray warnings)
        {
            foreach (var schedule in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().Where(s => !s.IsTemplate).OrderBy(s => s.Id.GetValue()))
            {
                var fields = schedule.Definition.GetFieldOrder().Select(id => schedule.Definition.GetField(id)).Where(f => f.GetName().IndexOf("level", StringComparison.OrdinalIgnoreCase) >= 0).Select(f => f.GetName()).ToList();
                if (fields.Count > 0) warnings.Add(new JObject { ["scheduleId"] = schedule.Id.GetValue(), ["schedule"] = schedule.Name, ["levelFields"] = new JArray(fields), ["fromLevel"] = from.Name });
            }
        }

        private static void Write(Document doc, string name, JObject item, JArray failed, Action action)
        {
            using (var transaction = new Transaction(doc, "MCP: " + name))
            {
                var options = transaction.GetFailureHandlingOptions(); options.SetFailuresPreprocessor(new BatchWriteFailuresPreprocessor()); options.SetClearAfterRollback(true); transaction.SetFailureHandlingOptions(options); transaction.Start();
                try { action(); if (transaction.Commit() != TransactionStatus.Committed) failed.Add(new JObject { ["id"] = item?["id"] ?? item?["viewId"], ["reason"] = "Transaction was not committed." }); }
                catch (Exception ex) { if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack(); failed.Add(Failure(item, ex)); }
            }
        }

        private static JObject Failure(JObject item, Exception ex) => new JObject { ["id"] = item?["id"] ?? item?["viewId"], ["reason"] = ex.Message };
        private static JObject Signature(Element e) { var box = e.get_BoundingBox(null); return new JObject { ["levelId"] = ModelSelectionUtils.GetLevelId(e).GetValue(), ["z"] = box == null ? JValue.CreateNull() : (box.Min.Z + box.Max.Z) / 2.0 }; }
        private static string UniqueViewName(Document doc, string baseName) { var names = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Select(v => v.Name), StringComparer.OrdinalIgnoreCase); for (var i = 1; ; i++) { var name = i == 1 ? baseName : baseName + " " + i; if (!names.Contains(name)) return name; } }
    }
}
