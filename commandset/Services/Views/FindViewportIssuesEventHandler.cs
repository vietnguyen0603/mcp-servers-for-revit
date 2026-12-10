using System.Globalization;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Views
{
    public class FindViewportIssuesEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Find Viewport Issues";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var toleranceMm = ReadTolerance(parameters);
            var sheets = ReadSheets(doc, parameters);
            var issues = new List<Issue>();
            var viewportCount = 0;

            foreach (var sheet in sheets)
            {
                var sheetOutline = sheet.Outline;
                var viewports = sheet.GetAllViewports()
                    .Select(id => doc.GetElement(id) as Viewport)
                    .Where(viewport => viewport != null)
                    .OrderBy(viewport => viewport.Id.GetValue())
                    .Select(viewport => new ViewportBox(viewport, viewport.GetBoxOutline()))
                    .ToList();
                viewportCount += viewports.Count;

                foreach (var viewport in viewports)
                {
                    if (IsOutside(viewport.Outline, sheetOutline, toleranceMm))
                        issues.Add(Issue.ForOutside(doc, sheet, viewport));
                }

                for (var i = 0; i < viewports.Count; i++)
                for (var j = i + 1; j < viewports.Count; j++)
                {
                    if (Overlaps(viewports[i].Outline, viewports[j].Outline, toleranceMm))
                        issues.Add(Issue.ForOverlap(doc, sheet, viewports[i], viewports[j]));
                }
            }

            var ordered = issues
                .OrderBy(issue => issue.SheetId)
                .ThenBy(issue => issue.ViewportId)
                .ThenBy(issue => issue.Type, StringComparer.Ordinal)
                .ToList();
            return Ok(
                $"Checked {sheets.Count} sheets and {viewportCount} viewports; found {ordered.Count} issues. " +
                "Title-block coverage is not checked because reliable title-block extents are unavailable across Revit 2020-2026.",
                new
                {
                    summary = new { sheetsChecked = sheets.Count, viewportsChecked = viewportCount, issueCount = ordered.Count },
                    issues = ordered.Select(issue => issue.ToResponse()).ToList()
                });
        }

        private static List<ViewSheet> ReadSheets(Document doc, JObject parameters)
        {
            var token = parameters["sheetIds"];
            if (token == null || token.Type == JTokenType.Null)
            {
                return new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .Where(sheet => !sheet.IsTemplate && !sheet.IsPlaceholder)
                    .OrderBy(sheet => sheet.Id.GetValue())
                    .ToList();
            }

            if (!(token is JArray ids))
                throw new ArgumentException("'sheetIds' must be an array of element-id strings.");

            var seen = new HashSet<long>();
            var sheets = new List<ViewSheet>();
            foreach (var idToken in ids)
            {
                if (idToken.Type != JTokenType.String || !long.TryParse(idToken.Value<string>(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var id) || id <= 0)
                    throw new ArgumentException("Each 'sheetIds' value must be a positive element-id string.");
                if (!seen.Add(id))
                    throw new ArgumentException($"Sheet {id} is listed more than once.");

                var sheet = doc.GetElement(id.ToRevitElementId()) as ViewSheet;
                if (sheet == null || sheet.IsTemplate || sheet.IsPlaceholder)
                    throw new ArgumentException($"Sheet {id} is not a usable non-placeholder sheet.");
                sheets.Add(sheet);
            }

            return sheets.OrderBy(sheet => sheet.Id.GetValue()).ToList();
        }

        private static double ReadTolerance(JObject parameters)
        {
            var token = parameters["toleranceMm"];
            if (token == null || token.Type == JTokenType.Null)
                return 0;
            if (token.Type != JTokenType.Integer && token.Type != JTokenType.Float)
                throw new ArgumentException("'toleranceMm' must be a finite number greater than or equal to zero.");
            var tolerance = token.Value<double>();
            if (tolerance < 0 || double.IsNaN(tolerance) || double.IsInfinity(tolerance))
                throw new ArgumentException("'toleranceMm' must be a finite number greater than or equal to zero.");
            return DocumentationUtils.MmToFeet(tolerance);
        }

        private static bool IsOutside(Outline viewport, BoundingBoxUV sheet, double tolerance)
        {
            return viewport.MinimumPoint.X < sheet.Min.U - tolerance || viewport.MaximumPoint.X > sheet.Max.U + tolerance ||
                   viewport.MinimumPoint.Y < sheet.Min.V - tolerance || viewport.MaximumPoint.Y > sheet.Max.V + tolerance;
        }

        private static bool Overlaps(Outline left, Outline right, double tolerance)
        {
            var width = Math.Min(left.MaximumPoint.X, right.MaximumPoint.X) - Math.Max(left.MinimumPoint.X, right.MinimumPoint.X);
            var height = Math.Min(left.MaximumPoint.Y, right.MaximumPoint.Y) - Math.Max(left.MinimumPoint.Y, right.MinimumPoint.Y);
            return width > tolerance && height > tolerance;
        }

        private sealed class ViewportBox
        {
            public ViewportBox(Viewport viewport, Outline outline)
            {
                Viewport = viewport;
                Outline = outline;
            }

            public Viewport Viewport { get; }
            public Outline Outline { get; }
        }

        private sealed class Issue
        {
            public long SheetId { get; private set; }
            public string SheetNumber { get; private set; }
            public long ViewportId { get; private set; }
            public string ViewName { get; private set; }
            public string Type { get; private set; }
            public string Detail { get; private set; }
            public Outline Outline { get; private set; }
            public long? OtherViewportId { get; private set; }
            public string OtherViewName { get; private set; }

            public static Issue ForOutside(Document doc, ViewSheet sheet, ViewportBox viewport)
            {
                return Create(doc, sheet, viewport, "outsideSheet", "Viewport outline extends beyond the sheet outline.", null);
            }

            public static Issue ForOverlap(Document doc, ViewSheet sheet, ViewportBox primary, ViewportBox other)
            {
                return Create(doc, sheet, primary, "overlapsViewport",
                    "Viewport outlines overlap. Reported once using the lower viewport id as primary.", other);
            }

            private static Issue Create(Document doc, ViewSheet sheet, ViewportBox viewport, string type, string detail,
                ViewportBox other)
            {
                return new Issue
                {
                    SheetId = sheet.Id.GetValue(),
                    SheetNumber = sheet.SheetNumber,
                    ViewportId = viewport.Viewport.Id.GetValue(),
                    ViewName = DocumentationUtils.ViewName(doc, viewport.Viewport.ViewId),
                    Type = type,
                    Detail = detail,
                    Outline = viewport.Outline,
                    OtherViewportId = other?.Viewport.Id.GetValue(),
                    OtherViewName = other == null ? null : DocumentationUtils.ViewName(doc, other.Viewport.ViewId)
                };
            }

            public JObject ToResponse()
            {
                var response = new JObject
                {
                    ["sheetId"] = SheetId,
                    ["sheetNumber"] = SheetNumber,
                    ["viewportId"] = ViewportId,
                    ["viewName"] = ViewName,
                    ["type"] = Type,
                    ["detail"] = Detail,
                    ["bboxMm"] = new JObject
                    {
                        ["x"] = DocumentationUtils.FeetToMm(Outline.MinimumPoint.X),
                        ["y"] = DocumentationUtils.FeetToMm(Outline.MinimumPoint.Y),
                        ["width"] = DocumentationUtils.FeetToMm(Outline.MaximumPoint.X - Outline.MinimumPoint.X),
                        ["height"] = DocumentationUtils.FeetToMm(Outline.MaximumPoint.Y - Outline.MinimumPoint.Y)
                    }
                };
                if (OtherViewportId != null)
                {
                    response["otherViewportId"] = OtherViewportId.Value;
                    response["otherViewName"] = OtherViewName;
                }
                return response;
            }
        }
    }
}
