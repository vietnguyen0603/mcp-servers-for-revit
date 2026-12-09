using System.IO;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Views
{
    /// <summary>
    ///     Activates a view (default: the active view), optionally zooms it to fit,
    ///     refreshes it and exports the visible region to a PNG so an agent can see
    ///     the result of its work. Changes only UI state; no transaction.
    /// </summary>
    public class CaptureViewEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Capture View";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var previous = uiDoc.ActiveView;
            var restoreActiveView = parameters.Value<bool?>("restoreActiveView") ?? false;
            var openBefore = new HashSet<long>(uiDoc.GetOpenUIViews().Select(v => v.ViewId.GetValue()));

            var viewId = parameters.Value<long?>("viewId");
            if (viewId.HasValue && viewId.Value != previous.Id.GetValue())
            {
                if (!(doc.GetElement(viewId.Value.ToRevitElementId()) is View view) || view.IsTemplate)
                    return Fail($"View {viewId.Value} was not found or is a view template.");
                DeactivateSheetOrViewport(uiDoc, doc, previous);
                uiDoc.ActiveView = view;
            }

            try
            {
                return Capture(uiDoc, parameters, restoreActiveView && uiDoc.ActiveView.Id != previous.Id);
            }
            finally
            {
                if (restoreActiveView)
                    RestoreActiveView(uiDoc, previous, openBefore);
            }
        }

        private static void DeactivateSheetOrViewport(UIDocument uiDoc, Document doc, View active)
        {
            if (active == null || (!(active is ViewSheet) && !new FilteredElementCollector(doc)
                    .OfClass(typeof(Viewport)).Cast<Viewport>().Any(viewport => viewport.ViewId == active.Id)))
                return;

            try
            {
                uiDoc.GetOpenUIViews().FirstOrDefault(view => view.ViewId == active.Id)?.Close();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        ///     Switches back to the view that was active before the capture and
        ///     closes the captured view's window if the capture opened it, so the
        ///     captured view can be deleted afterwards (Revit cannot delete the
        ///     active view).
        /// </summary>
        private static void RestoreActiveView(UIDocument uiDoc, View previous, HashSet<long> openBefore)
        {
            var captured = uiDoc.ActiveView;
            if (captured.Id == previous.Id)
                return;
            uiDoc.ActiveView = previous;
            if (openBefore.Contains(captured.Id.GetValue()))
                return;
            try
            {
                uiDoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == captured.Id)?.Close();
            }
            catch (Exception)
            {
                // Leaving the window open is harmless; the view is no longer active.
            }
        }

        private AIResult<object> Capture(UIDocument uiDoc, JObject parameters, bool willRestore)
        {
            var doc = uiDoc.Document;
            var active = uiDoc.ActiveView;
            var elementIds = parameters["elementIds"] as JArray;
            if (parameters["elementIds"] != null && elementIds == null)
                throw new ArgumentException("'elementIds' must be an array.");

            var zoomToFit = parameters.Value<bool?>("zoomToFit") ?? true;
            var zoomed = false;
            var elementsSkipped = new List<long>();
            if (elementIds != null)
            {
                var ids = elementIds.Select(token =>
                {
                    if (token.Type != JTokenType.Integer)
                        throw new ArgumentException("Each 'elementIds' item must be an integer.");
                    return token.Value<long>();
                }).Distinct().ToList();
                var visible = VisibleElementIds(doc, active);
                var points = new List<XYZ>();
                foreach (var id in ids)
                {
                    var element = doc.GetElement(id.ToRevitElementId());
                    if (element == null || visible == null || !visible.Contains(id))
                    {
                        elementsSkipped.Add(id);
                        continue;
                    }

                    var box = element.get_BoundingBox(active);
                    if (box == null || !box.Enabled)
                    {
                        elementsSkipped.Add(id);
                        continue;
                    }

                    points.AddRange(Corners(box));
                }

                var uiView = uiDoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == active.Id);
                if (points.Count > 0 && uiView != null)
                {
                    var rectangle = ZoomRectangle(active, points);
                    uiView.ZoomAndCenterRectangle(rectangle.Item1, rectangle.Item2);
                    zoomed = true;
                }
            }
            else if (zoomToFit)
            {
                var uiView = uiDoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == active.Id);
                if (uiView != null)
                {
                    uiView.ZoomToFit();
                    zoomed = true;
                }
            }

            uiDoc.RefreshActiveView();

            var requestedFolder = parameters.Value<string>("folder");
            var folder = ExportFileUtils.PrepareFolder(string.IsNullOrWhiteSpace(requestedFolder)
                ? Path.Combine(Path.GetTempPath(), "revit-mcp-captures")
                : requestedFolder);
            var prefix = "capture-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");

            // A view activated in this same call is not drawn yet, so its visible
            // region exports blank; zoom-to-fit renders the full extents instead,
            // which needs no on-screen graphics.
            var options = new ImageExportOptions
            {
                ExportRange = elementIds != null || !zoomToFit ? ExportRange.VisibleRegionOfCurrentView : ExportRange.SetOfViews,
                FilePath = Path.Combine(folder, prefix),
                HLRandWFViewsFileType = ImageFileType.PNG,
                ShadowViewsFileType = ImageFileType.PNG,
                ImageResolution = ImageResolution.DPI_150,
                ZoomType = ZoomFitType.FitToPage,
                PixelSize = Math.Max(64, Math.Min(4096, parameters.Value<int?>("pixelSize") ?? 1600)),
                FitDirection = FitDirectionType.Horizontal
            };
            if (elementIds == null && zoomToFit)
                options.SetViewsAndSheets(new List<ElementId> { active.Id });

            var before = ExportFileUtils.Snapshot(folder);
            doc.ExportImage(options);
            var file = ExportFileUtils.ChangedFiles(folder, before)
                .FirstOrDefault(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

            if (file == null)
                return Fail("Revit did not write the capture image.");

            // A remote MCP server cannot read this PC's disk, so it asks for the PNG inline
            var imageBase64 = (parameters.Value<bool?>("includeImage") ?? false)
                ? Convert.ToBase64String(File.ReadAllBytes(file))
                : null;

            if (elementIds == null)
                return Ok($"Captured '{active.Name}'{(zoomed ? " (zoomed to fit)" : "")}.", new
                {
                    viewId = active.Id.GetValue(),
                    viewName = active.Name,
                    viewType = active.ViewType.ToString(),
                    scale = active.ViewType == ViewType.DrawingSheet || active.ViewType == ViewType.Schedule
                        ? (int?)null
                        : active.Scale,
                    zoomedToFit = zoomed,
                    restoredActiveView = willRestore,
                    file,
                    imageBase64
                });

            return Ok($"Captured '{active.Name}'{(zoomed ? " (zoomed to requested elements)" : "")}.", new
            {
                viewId = active.Id.GetValue(),
                viewName = active.Name,
                viewType = active.ViewType.ToString(),
                scale = active.ViewType == ViewType.DrawingSheet || active.ViewType == ViewType.Schedule
                    ? (int?)null
                    : active.Scale,
                zoomedToFit = zoomed,
                zoomedToElements = zoomed,
                elementsSkipped,
                restoredActiveView = willRestore,
                file,
                imageBase64
            });
        }
        private static HashSet<long> VisibleElementIds(Document doc, View view)
        {
            try
            {
                return new FilteredElementCollector(doc, view.Id)
                    .WhereElementIsNotElementType()
                    .ToElementIds()
                    .Select(id => id.GetValue())
                    .ToHashSet();
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        private static Tuple<XYZ, XYZ> ZoomRectangle(View view, IEnumerable<XYZ> points)
        {
            var right = view.RightDirection;
            var up = view.UpDirection;
            var minRight = points.Min(point => point.DotProduct(right));
            var maxRight = points.Max(point => point.DotProduct(right));
            var minUp = points.Min(point => point.DotProduct(up));
            var maxUp = points.Max(point => point.DotProduct(up));
            if (maxRight - minRight < 1e-3)
            {
                minRight -= 0.5;
                maxRight += 0.5;
            }
            if (maxUp - minUp < 1e-3)
            {
                minUp -= 0.5;
                maxUp += 0.5;
            }

            var origin = view.Origin;
            var originRight = origin.DotProduct(right);
            var originUp = origin.DotProduct(up);
            return Tuple.Create(
                origin + right * (minRight - originRight) + up * (minUp - originUp),
                origin + right * (maxRight - originRight) + up * (maxUp - originUp));
        }
        private static IEnumerable<XYZ> Corners(BoundingBoxXYZ box)
        {
            var transform = box.Transform ?? Transform.Identity;
            foreach (var x in new[] { box.Min.X, box.Max.X })
            foreach (var y in new[] { box.Min.Y, box.Max.Y })
            foreach (var z in new[] { box.Min.Z, box.Max.Z })
                yield return transform.OfPoint(new XYZ(x, y, z));
        }
    }
}
