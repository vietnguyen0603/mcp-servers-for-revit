using System.IO;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RegisterGeometry;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Services.Modify;
using RevitMCPCommandSet.Services.DataExtraction.Query;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.DataExtraction
{
    /// <summary>
    ///     Diffs two open non-family documents element by element, keyed on
    ///     UniqueId. Read-only: no transaction is opened. Comparison logic
    ///     lives in RegisterGeometry (pure); this handler only extracts
    ///     records and caps/truncates the response rows.
    /// </summary>
    public class CompareDocumentsEventHandler : JsonParameterEventHandler
    {
        private const int DefaultMaxRows = 200;

        public override string GetName() => "Compare Documents";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            return RunWithApplication(uiDoc.Application, parameters);
        }

        protected override AIResult<object> RunWithApplication(UIApplication app, JObject parameters)
        {
            var documents = app.Application.Documents.Cast<Document>()
                .Where(d => !d.IsFamilyDocument)
                .OrderBy(d => d.Title, StringComparer.Ordinal)
                .ToList();
            if (documents.Count < 2)
                return Fail("Two open model documents are required to compare.");

            var a = Resolve(documents, parameters.Value<string>("documentA")) ?? documents[0];
            var b = Resolve(documents, parameters.Value<string>("documentB"), a);
            if (b == null)
                return Fail("documentA/documentB must match one open model document each by title substring.");
            if (ReferenceEquals(a, b))
                return Fail("documentA and documentB must be different documents.");

            var viewToken = (parameters["view"] as JObject)?["nameOrId"];
            var viewLabel = viewToken?.ToString();
            var viewA = ResolveView(a, viewToken);
            var viewB = ResolveView(b, viewToken);
            if (viewToken != null && (viewA == null || viewB == null))
                return Fail("View '" + viewLabel + "' was not found in both documents.");

            var categories = (parameters["categories"] as JArray)?.Values<string>().ToList();
            var compareParameters = (parameters["compareParameters"] as JArray)?.Values<string>().ToList();

            var recordsA = Extract(a, viewA, compareParameters);
            var recordsB = Extract(b, viewB, compareParameters);
            var comparison = DocumentComparisonEngine.Compare(recordsA, recordsB, categories, compareParameters);

            var maxRows = Math.Min(2000, Math.Max(1, parameters.Value<int?>("maxRows") ?? DefaultMaxRows));
            var truncated = comparison.AddedCount > maxRows
                            || comparison.RemovedCount > maxRows
                            || comparison.ChangedCount > maxRows;

            var response = new JObject
            {
                ["documentA"] = a.Title,
                ["documentB"] = b.Title,
                ["added"] = Rows(comparison.Added, maxRows),
                ["removed"] = Rows(comparison.Removed, maxRows),
                ["changed"] = ChangedRows(comparison.Changed, maxRows),
                ["summary"] = new JObject
                {
                    ["addedCount"] = comparison.AddedCount,
                    ["removedCount"] = comparison.RemovedCount,
                    ["changedCount"] = comparison.ChangedCount
                },
                ["truncated"] = truncated
            };

            var outFile = parameters.Value<string>("outFile");
            if (!string.IsNullOrWhiteSpace(outFile))
            {
                if (!Path.IsPathRooted(outFile)) throw new ArgumentException("outFile must be an absolute path.");
                var path = Path.GetFullPath(outFile);
                ExportElementDataEventHandler.EnsureSafePath(path, a);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var full = new JObject
                {
                    ["documentA"] = a.Title,
                    ["documentB"] = b.Title,
                    ["added"] = Rows(comparison.Added, int.MaxValue),
                    ["removed"] = Rows(comparison.Removed, int.MaxValue),
                    ["changed"] = ChangedRows(comparison.Changed, int.MaxValue),
                    ["summary"] = response["summary"]
                };
                File.WriteAllText(path, JsonConvert.SerializeObject(full, Formatting.Indented), new UTF8Encoding(false));
                response["outFile"] = path;
                response["bytes"] = new FileInfo(path).Length;
            }
            else if (truncated)
            {
                response["outFileHint"] = "Rows were truncated; pass outFile for the full diff.";
            }

            return Ok("Compared: " + comparison.AddedCount + " added, "
                      + comparison.RemovedCount + " removed, " + comparison.ChangedCount + " changed.", response);
        }

        private static Document Resolve(List<Document> documents, string substring, Document except = null)
        {
            if (string.IsNullOrWhiteSpace(substring))
                return documents.FirstOrDefault(d => except == null || !ReferenceEquals(d, except));
            var matches = documents
                .Where(d => d.Title.IndexOf(substring.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        private static View ResolveView(Document doc, JToken nameOrId)
        {
            if (nameOrId == null || nameOrId.Type == JTokenType.Null)
                return null;
            if (nameOrId.Type == JTokenType.Integer && nameOrId.Value<long>() > 0)
                return doc.GetElement(nameOrId.Value<long>().ToRevitElementId()) as View;
            var text = nameOrId.ToString().Trim();
            if (text.Length == 0)
                return null;
            if (long.TryParse(text, out var id))
                return doc.GetElement(id.ToRevitElementId()) as View;
            return new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(v => !v.IsTemplate
                                     && string.Equals(v.Name, text, StringComparison.OrdinalIgnoreCase));
        }

        private static List<DocumentElementRecord> Extract(Document doc, View view, List<string> compareParameters)
        {
            var collector = view == null
                ? new FilteredElementCollector(doc).WhereElementIsNotElementType()
                : new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType();
            var records = new List<DocumentElementRecord>();
            foreach (var element in collector)
            {
                var uniqueId = element.UniqueId;
                if (string.IsNullOrEmpty(uniqueId)) continue;
                var type = doc.GetElement(element.GetTypeId());
                var parameters = new Dictionary<string, string>();
                if (compareParameters != null)
                {
                    foreach (var name in compareParameters)
                    {
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        var parameter = ParameterExpression.FindParameter(element, name)
                                        ?? (type == null ? null : ParameterExpression.FindParameter(type, name));
                        parameters[name] = parameter == null ? null : ParameterExpression.Display(doc, parameter);
                    }
                }

                records.Add(new DocumentElementRecord(
                    uniqueId,
                    element.Category?.Name ?? string.Empty,
                    element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
                    type?.Name ?? element.Name,
                    parameters));
            }

            return records;
        }

        private static JArray Rows(IEnumerable<DocumentElementRecord> records, int max)
        {
            return new JArray(records.Take(max).Select(r => new JObject
            {
                ["uniqueId"] = r.UniqueId,
                ["category"] = r.Category,
                ["mark"] = r.Mark,
                ["typeName"] = r.TypeName
            }));
        }

        private static JArray ChangedRows(IEnumerable<DocumentElementChange> changes, int max)
        {
            return new JArray(changes.Take(max).Select(c => new JObject
            {
                ["uniqueId"] = c.UniqueId,
                ["category"] = c.Category,
                ["field"] = c.Field,
                ["a"] = c.ValueA,
                ["b"] = c.ValueB
            }));
        }
    }
}
