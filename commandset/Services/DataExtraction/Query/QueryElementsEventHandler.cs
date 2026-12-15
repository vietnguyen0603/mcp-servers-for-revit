using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.DataExtraction.Query
{
    public class QueryElementsEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Query Elements";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters) => RunWithDocuments(uiDoc.Document, new[] { uiDoc.Document }, parameters);

        protected override AIResult<object> RunWithApplication(UIApplication app, JObject parameters)
        {
            var active = app.ActiveUIDocument?.Document;
            if (active == null) return Fail("No active Revit document.");
            return RunWithDocuments(active, QueryDocumentSupport.Documents(app, active, parameters), parameters);
        }

        internal static AIResult<object> RunWithDocuments(Document active, IEnumerable<Document> documents, JObject parameters)
        {
            var service = new ElementQueryService();
            var records = new List<JObject>();
            var total = 0;
            foreach (var doc in documents)
            {
                foreach (var view in QueryDocumentSupport.Views(doc, parameters["view"] as JObject))
                {
                    var queryParameters = (JObject)parameters.DeepClone();
                    queryParameters["limit"] = 20000;
                    queryParameters["offset"] = 0;
                    var query = service.Query(doc, queryParameters, view);
                    total += query.Total;
                    records.AddRange(query.Records);
                    for (var offset = 20000; offset < query.Total; offset += 20000)
                    {
                        queryParameters["offset"] = offset;
                        records.AddRange(service.Query(doc, queryParameters, view).Records);
                    }
                    foreach (var record in records.Skip(Math.Max(0, records.Count - query.Total)))
                    {
                        if (documents.Count() > 1) record["document"] = doc.Title;
                    }
                }
            }

            var limit = Math.Min(20000, Math.Max(0, parameters.Value<int?>("limit") ?? 2000));
            records = records.Skip(Math.Max(0, parameters.Value<int?>("offset") ?? 0)).Take(limit).ToList();
            var response = new JObject
            {
                ["success"] = true,
                ["total"] = total,
                ["returned"] = records.Count,
                ["records"] = new JArray(records),
                ["truncated"] = total > records.Count
            };
            var wireUnits = WireUnits.Resolve(active);
            if (wireUnits.IsImperial) response["units"] = wireUnits.WireUnit;
            if (parameters.Value<string>("groupBy") != null) response["groups"] = Groups(records, parameters);
            return Ok($"Found {total} element(s).", response);
        }

        private static JArray Groups(IEnumerable<JObject> records, JObject parameters)
        {
            var groupBy = parameters.Value<string>("groupBy");
            var aggregate = parameters["aggregate"] as JObject;
            var groups = records.GroupBy(r => GroupKey(r, groupBy)).OrderBy(g => g.Key, StringComparer.Ordinal);
            var output = new JArray();
            foreach (var group in groups)
            {
                var item = new JObject { ["key"] = group.Key, ["count"] = group.Count() };
                if (aggregate != null)
                {
                    var values = group.Select(r => Numeric(r, aggregate.Value<string>("parameter"))).Where(v => v.HasValue).Select(v => v.Value).ToList();
                    var aggregates = new JObject();
                    foreach (var op in aggregate["ops"]?.Values<string>() ?? Enumerable.Empty<string>())
                    {
                        if (op == "count") aggregates[op] = group.Count();
                        else if (values.Count > 0 && op == "min") aggregates[op] = values.Min();
                        else if (values.Count > 0 && op == "max") aggregates[op] = values.Max();
                        else if (values.Count > 0 && op == "avg") aggregates[op] = values.Average();
                    }
                    item["aggregates"] = aggregates;
                }
                output.Add(item);
            }
            return output;
        }

        private static string GroupKey(JObject record, string groupBy)
        {
            var key = groupBy == "type" ? "type" : groupBy == "category" ? "category" : groupBy == "markPrefix" ? "mark" : "level";
            var value = record.Value<string>(key) ?? string.Empty;
            var period = value.IndexOf('.');
            return groupBy == "markPrefix" && period >= 0 ? value.Substring(0, period) : value;
        }

        private static double? Numeric(JObject record, string name)
        {
            var value = record[name] ?? record["parameters"]?[name];
            return value != null && double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : (double?)null;
        }
    }

    internal static class QueryDocumentSupport
    {
        internal static IEnumerable<Document> Documents(UIApplication app, Document active, JObject parameters)
        {
            if (parameters.Value<bool?>("documentAll") == true)
                return app.Application.Documents.Cast<Document>().Where(d => !d.IsFamilyDocument).OrderBy(d => d.Title, StringComparer.Ordinal).ToList();
            var title = parameters.Value<string>("document");
            if (string.IsNullOrWhiteSpace(title)) return new[] { active };
            var matches = app.Application.Documents.Cast<Document>().Where(d => d.Title.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count == 0) throw new ArgumentException($"No open document title contains '{title}'.");
            return matches;
        }

        internal static IEnumerable<View> Views(Document doc, JObject request)
        {
            if (request == null) return new View[] { null };
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate);
            if (request["id"] != null)
            {
                var view = doc.GetElement(request.Value<long>("id").ToRevitElementId()) as View;
                if (view == null) throw new ArgumentException($"View {request["id"]} was not found in '{doc.Title}'.");
                return new[] { view };
            }
            var text = request.Value<string>("nameContains");
            var matches = views.Where(v => v.Name.IndexOf(text ?? string.Empty, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count == 0) throw new ArgumentException($"No view name contains '{text}'.");
            return matches;
        }
    }
}
