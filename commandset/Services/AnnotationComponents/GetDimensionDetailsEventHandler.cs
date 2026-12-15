using System.Globalization;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.AnnotationComponents
{
    public class GetDimensionDetailsEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Get Dimension Details";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var units = WireUnits.Resolve(doc);
            var viewId = parameters.Value<long?>("viewId");
            var requestedIds = parameters["dimensionIds"]?.ToObject<List<long>>();
            var ids = requestedIds == null ? null : new HashSet<long>(requestedIds);
            var limit = Math.Max(1, Math.Min(parameters.Value<int?>("limit") ?? 500, 5000));

            var matching = new FilteredElementCollector(doc)
                .OfClass(typeof(Dimension))
                .Cast<Dimension>()
                .Where(d => !viewId.HasValue || d.OwnerViewId.GetValue() == viewId.Value)
                .Where(d => ids == null || ids.Contains(d.Id.GetValue()))
                .OrderBy(d => d.Id.GetValue())
                .ToList();

            var dimensions = matching.Take(limit).Select(d => Describe(doc, d, units)).ToList();
            var response = JObject.FromObject(new
            {
                dimensions,
                total = matching.Count,
                truncated = matching.Count > dimensions.Count
            });
            if (units.IsImperial)
                response["units"] = units.WireUnit;
            return Ok($"Found {matching.Count} dimensions.", response);
        }

        private static object Describe(Document doc, Dimension dimension, WireUnits units)
        {
            var value = dimension.Value;
            var result = new JObject
            {
                ["id"] = dimension.Id.GetValue(),
                ["ownerViewId"] = dimension.OwnerViewId == ElementId.InvalidElementId
                    ? (long?)null
                    : dimension.OwnerViewId.GetValue(),
                ["dimensionTypeName"] = doc.GetElement(dimension.GetTypeId())?.Name,
                [units.Key("valueMm")] = value.HasValue ? (double?)units.FromInternal(value.Value) : null,
                ["valueFeetInches"] = value.HasValue ? FeetInches(value.Value) : null,
                ["references"] = JToken.FromObject(References(doc, dimension))
            };
            if (units.IsImperial)
                result["units"] = units.WireUnit;
            return result;
        }

        private static List<object> References(Document doc, Dimension dimension)
        {
            var references = new List<object>();
            try
            {
                var source = dimension.References;
                for (var index = 0; index < Math.Min(source.Size, 20); index++)
                {
                    var element = doc.GetElement(source.get_Item(index).ElementId);
                    references.Add(new
                    {
                        elementId = source.get_Item(index).ElementId.GetValue(),
                        mark = element?.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString()
                    });
                }
            }
            catch (InvalidOperationException)
            {
            }

            return references;
        }

        private static string FeetInches(double feet)
        {
            var sign = feet < 0 ? "-" : string.Empty;
            var totalInches = Math.Round(Math.Abs(feet) * 12, 3);
            var wholeFeet = (long)(totalInches / 12);
            var inches = totalInches - wholeFeet * 12;
            if (inches >= 12)
            {
                wholeFeet++;
                inches = 0;
            }

            return sign + wholeFeet + "'-" + inches.ToString("0.###", CultureInfo.InvariantCulture) + "\"";
        }
    }
}
