using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Views
{
    public class LinkPdfEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Link PDF";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
#if REVIT2022_OR_GREATER
            var doc = uiDoc.Document;
            var path = parameters.Value<string>("path")?.Trim();
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("'path' is required.");
            if (!IsAbsolutePath(path))
                throw new ArgumentException("'path' must be an absolute path.");
            if (!string.Equals(System.IO.Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Only .pdf files are supported.");
            if (!System.IO.File.Exists(path))
                throw new ArgumentException($"File not found: {path}");
#if !REVIT2024_OR_GREATER
            if (!OptionalFunctionalityUtils.IsPDFImportAvailable())
                throw new ArgumentException("PDF import is unavailable in this Revit installation; a PDF import add-in or module may be missing.");
#endif

            var viewId = DocumentationUtils.ReadId(parameters, "viewId");
            var view = DocumentationUtils.GetElement<View>(doc, viewId);
            if (viewId != null && view == null)
                throw new ArgumentException("'viewId' does not refer to a view.");
            view = view ?? uiDoc.ActiveView;
            if (view == null)
                throw new ArgumentException("A target view is required (no active view).");
            if (!ImageInstance.IsValidView(view))
                throw new ArgumentException($"View '{view.Name}' ({view.ViewType}) cannot host PDF images.");

            var page = parameters.Value<int?>("page") ?? 1;
            if (page < 1)
                throw new ArgumentException("'page' must be at least 1.");

            var mode = (parameters.Value<string>("mode") ?? "link").Trim().ToLowerInvariant();
            var source = mode == "link"
                ? ImageTypeSource.Link
                : mode == "import"
                    ? ImageTypeSource.Import
                    : throw new ArgumentException("'mode' must be 'link' or 'import'.");
            var placementPoint = PlacementPoint(parameters.Value<string>("placementPoint"));
            // Sheets are paper space (mm); model/drafting views follow the wire unit (mm metric, decimal feet imperial).
            var units = WireUnits.Resolve(doc);
            var onSheet = view is ViewSheet;
            var location = (onSheet ? DocumentationUtils.ReadPointMm(parameters["location"]) : units.ReadPoint(parameters["location"])) ?? XYZ.Zero;
            var sizeImperial = !onSheet && units.IsImperial;
            var elevation = view is ViewPlan viewPlan
                ? viewPlan.GenLevel?.Elevation ?? 0
                : 0;
            var placement = new XYZ(location.X, location.Y, elevation);

            ImageType imageType;
            ImageInstance imageInstance;
            using (var transaction = DocumentationUtils.StartTransaction(doc, mode == "link" ? "MCP: Link PDF" : "MCP: Import PDF"))
            {
                var options = new ImageTypeOptions(path, false, source) { PageNumber = page };
                imageType = ImageType.Create(doc, options);
                imageInstance = ImageInstance.Create(doc, view, imageType.Id,
                    new ImagePlacementOptions(placement, placementPoint));
                doc.Regenerate();

                var status = transaction.Commit();
                if (status != TransactionStatus.Committed)
                    return Fail($"PDF {mode} was not committed ({status}).");
            }

            var response = new JObject
            {
                ["imageTypeId"] = imageType.Id.GetValue(),
                ["imageInstanceId"] = imageInstance.Id.GetValue(),
                ["viewId"] = view.Id.GetValue(),
                ["viewName"] = view.Name,
                ["filePath"] = path,
                ["page"] = page,
                ["mode"] = mode,
                [sizeImperial ? "width" : "widthMm"] = sizeImperial ? imageInstance.Width : DocumentationUtils.FeetToMm(imageInstance.Width),
                [sizeImperial ? "height" : "heightMm"] = sizeImperial ? imageInstance.Height : DocumentationUtils.FeetToMm(imageInstance.Height)
            };
            if (sizeImperial)
                response["units"] = "ft";
            return Ok($"{(mode == "link" ? "Linked" : "Imported")} '{System.IO.Path.GetFileName(path)}' in '{view.Name}'.", response);
#else
            throw new ArgumentException("PDF import is unavailable in this Revit version; a PDF import add-in or module may be missing.");
#endif
        }

#if REVIT2022_OR_GREATER
        private static bool IsAbsolutePath(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal)
                   || path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':'
                   && (path[2] == '\\' || path[2] == '/');
        }

        private static BoxPlacement PlacementPoint(string value)
        {
            switch ((value ?? "center").Trim().ToLowerInvariant())
            {
                case "topleft": return BoxPlacement.TopLeft;
                case "center": return BoxPlacement.Center;
                case "topright": return BoxPlacement.TopRight;
                case "bottomleft": return BoxPlacement.BottomLeft;
                case "bottomright": return BoxPlacement.BottomRight;
                default: throw new ArgumentException("'placementPoint' must be topLeft, center, topRight, bottomLeft or bottomRight.");
            }
        }
#endif
    }
}
