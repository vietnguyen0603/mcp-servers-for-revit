using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;
using System.IO;

namespace RevitMCPCommandSet.Services.DataExtraction
{
    public class ExportIfcEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Export IFC";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var mode = parameters.Value<string>("mode");
            if (mode != "export" && mode != "link")
                throw new ArgumentException("'mode' must be export or link.");

            return mode == "export" ? Export(uiDoc.Document, parameters) : Link(uiDoc.Document, parameters);
        }

        private static AIResult<object> Export(Document doc, JObject parameters)
        {
            var path = RequiredIfcPath(parameters.Value<string>("path"), "output");
            var scope = parameters["scope"];
            var options = new IFCExportOptions { FileVersion = ResolveSchema(parameters.Value<string>("schema") ?? "IFC2X3") };
            ConfigureScope(doc, options, scope);
            ConfigureUnits(options, parameters.Value<string>("units"));

            var directory = Path.GetDirectoryName(path);
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            bool exported;
            using (var transaction = new Transaction(doc, "Export IFC"))
            {
                transaction.Start();
                try
                {
                    exported = doc.Export(directory, Path.GetFileName(path), options);
                }
                finally
                {
                    transaction.RollBack();
                }
            }
            if (!exported) return Fail("IFC export was not completed by Revit.");

            return Ok("IFC export completed.", new JObject
            {
                ["mode"] = "export",
                ["path"] = path,
                ["schema"] = parameters.Value<string>("schema") ?? "IFC2X3",
                ["scope"] = scope ?? "whole"
            });
        }

        private static AIResult<object> Link(Document doc, JObject parameters)
        {
            if (!int.TryParse(doc.Application.VersionNumber, out var version) || version < 2024)
                return Fail("IFC link mode requires Revit 2024+.");

            var path = RequiredIfcPath(parameters.Value<string>("path"), "source");
            if (!File.Exists(path)) throw new ArgumentException($"IFC source file does not exist: {path}");
            return Fail("IFC link mode is deferred: Revit requires an imported intermediate RVT for native IFC links. Use export mode.");
        }

        private static string RequiredIfcPath(string path, string kind)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
                throw new ArgumentException($"{kind} path must be an absolute .ifc path.");
            path = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(path), ".ifc", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"{kind} path must end in .ifc.");
            return path;
        }

        private static IFCVersion ResolveSchema(string schema)
        {
            var expected = schema == "IFC2X3" ? "IFC2X3" : schema;
            var value = Enum.GetValues(typeof(IFCVersion)).Cast<IFCVersion>()
                .FirstOrDefault(candidate => candidate.ToString().StartsWith(expected, StringComparison.OrdinalIgnoreCase));
            if (EqualityComparer<IFCVersion>.Default.Equals(value, default) && !typeof(IFCVersion).GetEnumNames().Any(name => name.StartsWith(expected, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"IFC schema '{schema}' is not available in this Revit version.");
            return value;
        }

        private static void ConfigureScope(Document doc, IFCExportOptions options, JToken scope)
        {
            if (scope == null || scope.Type == JTokenType.String && scope.Value<string>() == "whole") return;
            if (!(scope is JObject value)) throw new ArgumentException("scope must be 'whole' or an object.");
            if (value["categories"] != null || value["elementIds"] != null)
                throw new ArgumentException("IFC export supports whole-model or viewId scope; category and elementIds scopes are not supported by Revit IFC export.");
            var viewId = value.Value<long?>("viewId");
            if (!viewId.HasValue) return;
            var view = doc.GetElement(viewId.Value.ToRevitElementId()) as View;
            if (view == null) throw new ArgumentException($"View {viewId.Value} was not found.");
            options.FilterViewId = view.Id;
            options.AddOption("ExportVisibleElementsInView", "true");
        }

        private static void ConfigureUnits(IFCExportOptions options, string units)
        {
            if (string.IsNullOrWhiteSpace(units)) return;
            if (units != "millimeters" && units != "meters") throw new ArgumentException("units must be millimeters or meters.");
            options.AddOption("UnitsInMM", (units == "millimeters").ToString().ToLowerInvariant());
        }
    }
}
