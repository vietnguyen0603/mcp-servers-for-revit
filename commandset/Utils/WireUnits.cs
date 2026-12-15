using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Utils
{
    public sealed class WireUnits
    {
        private WireUnits(string lengthUnitTypeId)
        {
            LengthUnitTypeId = lengthUnitTypeId;
            IsImperial = IsFeetFamily(lengthUnitTypeId);
        }

        public bool IsImperial { get; }

        public string WireUnit => IsImperial ? "ft" : "mm";

        public string LengthUnitTypeId { get; }

        public static WireUnits Resolve(Document document)
        {
            if (document == null)
                return new WireUnits(null);

#if REVIT2022_OR_GREATER
            var unitTypeId = document.GetUnits().GetFormatOptions(SpecTypeId.Length).GetUnitTypeId();
            return new WireUnits(unitTypeId?.TypeId);
#else
            var displayUnitType = document.GetUnits().GetFormatOptions(UnitType.UT_Length).DisplayUnits;
            return new WireUnits(displayUnitType.ToString());
#endif
        }

        public double ToInternal(double wireValue)
        {
            return IsImperial ? wireValue : DocumentationUtils.MmToFeet(wireValue);
        }

        public double FromInternal(double feet)
        {
            return IsImperial ? feet : DocumentationUtils.FeetToMm(feet);
        }

        /// <summary>Scale an already-computed mm value to the wire unit.</summary>
        public double ScaleFromMm(double mm) => IsImperial ? mm / DocumentationUtils.MmPerFoot : mm;

        public XYZ ReadPoint(JToken token)
        {
            if (token == null || token.Type != JTokenType.Object)
                return null;

            var x = token.Value<double?>("x");
            var y = token.Value<double?>("y");
            if (x == null || y == null)
                throw new ArgumentException($"Point requires numeric 'x' and 'y' ({WireUnit}).");

            var z = token.Value<double?>("z") ?? 0;
            return new XYZ(ToInternal(x.Value), ToInternal(y.Value), ToInternal(z));
        }

        public object Point(XYZ point)
        {
            return point == null
                ? null
                : new { x = FromInternal(point.X), y = FromInternal(point.Y), z = FromInternal(point.Z) };
        }

        public string Key(string key)
        {
            return IsImperial && key != null && key.EndsWith("Mm", StringComparison.Ordinal)
                ? key.Substring(0, key.Length - 2)
                : key;
        }

        /// <summary>
        ///     Projects a register response envelope in ft mode: only the
        ///     model-space "records" array is recursively projected (terminal
        ///     "Mm" keys renamed after scaling). Envelope metadata
        ///     (schemaVersion, snapshot, filters, page, warnings) keeps its
        ///     original keys and values, which remain millimetres/canonical.
        ///     Applied only in ft mode; mm mode must not call this.
        /// </summary>
        public static JObject ProjectRecordsToFt(JObject envelope)
        {
            if (envelope == null) return null;
            var result = (JObject)envelope.DeepClone();
            if (result.Property("records")?.Value is JArray records)
                result["records"] = ProjectToFt(records);
            return result;
        }

        /// <summary>
        ///     Recursively renames every JSON property whose name ends with
        ///     the terminal suffix "Mm" to the same name without the suffix.
        ///     Applied only in ft mode; mm mode must not call this.
        /// </summary>
        public static JToken ProjectToFt(JToken token)
        {
            if (token == null) return null;
            if (token is JObject obj)
            {
                var result = new JObject();
                foreach (var prop in obj.Properties())
                {
                    var name = prop.Name.EndsWith("Mm", System.StringComparison.Ordinal)
                        ? prop.Name.Substring(0, prop.Name.Length - 2)
                        : prop.Name;
                    result[name] = ProjectToFt(prop.Value);
                }
                return result;
            }
            if (token is JArray arr)
            {
                var result = new JArray();
                foreach (var item in arr)
                    result.Add(ProjectToFt(item));
                return result;
            }
            return token;
        }

        private static bool IsFeetFamily(string unitTypeId)
        {
            var unit = (unitTypeId ?? string.Empty).ToLowerInvariant();
            return unit.Contains("feet") || unit.Contains("architectural") || unit.Contains("engineering");
        }
    }
}
