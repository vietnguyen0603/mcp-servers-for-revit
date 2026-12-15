using System.Globalization;
using System.IO;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.DataExtraction.Query
{
    public class ExportElementDataEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Export Element Data";
        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters) => Export(uiDoc.Document, new[] { uiDoc.Document }, parameters);

        protected override AIResult<object> RunWithApplication(UIApplication app, JObject parameters)
        {
            var active = app.ActiveUIDocument?.Document;
            return active == null ? Fail("No active Revit document.") : Export(active, QueryDocumentSupport.Documents(app, active, parameters), parameters);
        }

        private static AIResult<object> Export(Document active, IEnumerable<Document> documents, JObject parameters)
        {
            var path = parameters.Value<string>("path");
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) throw new ArgumentException("path must be an absolute path.");
            path = Path.GetFullPath(path);
            EnsureSafePath(path, active);
            if (File.Exists(path) && parameters.Value<bool?>("overwrite") != true) throw new ArgumentException("Output path already exists; set overwrite:true to replace it.");
            var format = parameters.Value<string>("format") ?? Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            if (format != "csv" && format != "json") throw new ArgumentException("format must be csv or json (or use a .csv/.json path).");

            var service = new ElementQueryService();
            var records = new List<JObject>();
            foreach (var doc in documents)
            {
                foreach (var view in QueryDocumentSupport.Views(doc, parameters["view"] as JObject))
                {
                    var queryInput = (JObject)parameters.DeepClone();
                    queryInput["limit"] = 20000;
                    queryInput["offset"] = 0;
                    var query = service.Query(doc, queryInput, view);
                    records.AddRange(query.Records);
                    for (var offset = 20000; offset < query.Total; offset += 20000)
                    {
                        queryInput["offset"] = offset;
                        records.AddRange(service.Query(doc, queryInput, view).Records);
                    }
                }
            }
            var columns = Columns(records);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (format == "json") File.WriteAllText(path, JsonConvert.SerializeObject(records, Formatting.Indented), new UTF8Encoding(true));
            else File.WriteAllText(path, Csv(records, columns, parameters.Value<string>("delimiter") ?? ";"), new UTF8Encoding(true));
            var inlineMax = Math.Max(0, parameters.Value<int?>("inlineMax") ?? 50);
            var response = new JObject { ["success"] = true, ["path"] = path, ["bytes"] = new FileInfo(path).Length, ["total"] = records.Count, ["columns"] = new JArray(columns), ["inline"] = new JArray(records.Take(inlineMax)) };
            var wireUnits = WireUnits.Resolve(active);
            if (wireUnits.IsImperial) response["units"] = wireUnits.WireUnit;
            return Ok($"Exported {records.Count} element(s).", response);
        }

        internal static void EnsureSafePath(string path, Document active)
        {
            var roots = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Path.GetTempPath() };
            if (!string.IsNullOrWhiteSpace(active.PathName)) roots.Add(Path.GetDirectoryName(active.PathName));
            if (!roots.Any(root => IsInside(path, root))) throw new ArgumentException("path must be under the user profile, temp directory, or active project folder.");
        }

        private static bool IsInside(string path, string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return false;
            root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        private static List<string> Columns(IEnumerable<JObject> records) => records.SelectMany(Flatten).Select(p => p.Key).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
        private static IEnumerable<KeyValuePair<string, string>> Flatten(JObject record)
        {
            foreach (var property in record.Properties())
            {
                if (property.Name == "parameters" && property.Value is JObject parameters)
                    foreach (var parameter in parameters.Properties()) yield return new KeyValuePair<string, string>(parameter.Name, parameter.Value.ToString(Formatting.None));
                else yield return new KeyValuePair<string, string>(property.Name, property.Value.Type == JTokenType.String ? property.Value.Value<string>() : property.Value.ToString(Formatting.None));
            }
        }

        private static string Csv(IEnumerable<JObject> records, IReadOnlyList<string> columns, string delimiter)
        {
            if (string.IsNullOrEmpty(delimiter)) throw new ArgumentException("delimiter cannot be empty.");
            var lines = new List<string> { string.Join(delimiter, columns.Select(c => Quote(c, delimiter))) };
            foreach (var record in records)
            {
                var values = Flatten(record).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);
                lines.Add(string.Join(delimiter, columns.Select(c => Quote(values.TryGetValue(c, out var value) ? value : string.Empty, delimiter))));
            }
            return string.Join(Environment.NewLine, lines);
        }

        private static string Quote(string value, string delimiter) => value.IndexOf('"') >= 0 || value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0 || value.Contains(delimiter) ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
