using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.AnnotationComponents
{
    /// <summary>
    ///     Creates text notes. Locations are in the project wire unit (mm metric,
    ///     decimal feet imperial) for model/drafting views and sheet millimetres
    ///     for sheets; width is paper-space millimetres.
    ///     Optional leaders (end/elbow points in the same coordinates as location)
    ///     and whole-note formatting are applied after creation. The type is
    ///     textNoteTypeId, else textNoteTypeName (exact, then unique partial match).
    /// </summary>
    public class CreateTextNoteEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Create Text Note";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var items = DocumentationUtils.RequireArray(parameters, "notes");
            List<TextNoteType> textNoteTypes = null;
            var units = WireUnits.Resolve(doc);
            var results = DocumentationUtils.RunBatch(doc, "MCP: Create Text Notes", items, item =>
            {
                var text = item.Value<string>("text");
                if (string.IsNullOrEmpty(text))
                    throw new ArgumentException("'text' is required.");
                var view = DocumentationUtils.GetElement<View>(doc, DocumentationUtils.ReadId(item, "viewId"))
                           ?? uiDoc.ActiveView;
                // Sheets are paper space (always mm); model and drafting views follow the wire unit.
                var onSheet = view is ViewSheet;
                var location = (onSheet ? DocumentationUtils.ReadPointMm(item["location"]) : units.ReadPoint(item["location"]))
                               ?? throw new ArgumentException($"'location' is required ({(onSheet ? "mm" : units.WireUnit)}).");
                if (view.IsTemplate)
                    throw new ArgumentException("Text notes cannot be placed in a view template.");

                var typeName = item.Value<string>("textNoteTypeName");
                var typeId = DocumentationUtils.ReadId(item, "textNoteTypeId") is long requested
                    ? DocumentationUtils.GetElement<TextNoteType>(doc, requested)?.Id
                      ?? throw new ArgumentException($"textNoteTypeId {requested} is not a text note type.")
                    : !string.IsNullOrWhiteSpace(typeName)
                        ? TypeNameResolver.Resolve(textNoteTypes ?? (textNoteTypes = new FilteredElementCollector(doc)
                            .OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList()), typeName, "Text note type").Id
                        : doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);

                var options = new TextNoteOptions(typeId)
                {
                    HorizontalAlignment = DocumentationUtils.ParseEnum(item.Value<string>("horizontalAlignment"),
                        HorizontalTextAlignment.Left),
                    Rotation = (item.Value<double?>("rotationDegrees") ?? 0) * Math.PI / 180
                };

                var fitWidth = item.Value<bool?>("fitWidth") ?? false;
                var measure = item.Value<bool?>("measure") ?? false;
                var width = item.Value<double?>("width");
                var note = !fitWidth && width is double w && w > 0
                    ? TextNote.Create(doc, view.Id, location, DocumentationUtils.MmToFeet(w), text, options)
                    : TextNote.Create(doc, view.Id, location, text, options);

                TextNoteStyling.ApplyFormat(note, item["format"]);
                // Fit before leaders: the shoulder positions depend on the final box width.
                double? fittedWidth = null;
                if (fitWidth)
                    fittedWidth = DocumentationUtils.FeetToMm(TextNoteMeasure.FitWidth(doc, note));
                TextNoteStyling.ApplyAttachments(note, item);
                TextNoteStyling.AddLeaders(doc, note, view, item["leaders"]);

                object extents = null;
                if (measure)
                {
                    doc.Regenerate();
                    extents = TextNoteMeasure.Describe(doc, note, TextNoteMeasure.MeasureUnwrapped(doc, note));
                }

                return new
                {
                    textNoteId = note.Id.GetValue(),
                    viewId = view.Id.GetValue(),
                    textNoteTypeId = note.GetTypeId().GetValue(),
                    leaderCount = note.LeaderCount,
                    fittedWidth,
                    extents
                };
            });

            var summary = JObject.FromObject(DocumentationUtils.Summarize(results));
            if (units.IsImperial)
                summary["units"] = "ft";
            return Ok($"Created {results.Count(r => r.Value<bool>("success"))} of {results.Count} text notes.", summary);
        }
    }
}
