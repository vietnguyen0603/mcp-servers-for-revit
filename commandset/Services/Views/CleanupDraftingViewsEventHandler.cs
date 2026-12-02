using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Views
{
    public class CleanupDraftingViewsEventHandler : JsonParameterEventHandler
    {
        public override string GetName() => "Cleanup Drafting Views";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            var doc = uiDoc.Document;
            var matches = FindMatches(doc, parameters)
                .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(v => v.Id.GetValue())
                .ToList();
            var matched = new JArray(matches.Select(v => new JObject
            {
                ["id"] = v.Id.GetValue(),
                ["name"] = v.Name
            }));

            if (parameters.Value<bool?>("dryRun") ?? false)
                return Ok($"Dry run: {matches.Count} drafting view(s) match.", new JObject
                {
                    ["matches"] = matched,
                    ["total"] = matches.Count
                });

            if (matches.Count == 0)
                return Ok("No drafting views match.", new JObject { ["deleted"] = new JArray(), ["total"] = 0 });

            using (var transaction = new Transaction(doc, "MCP: Cleanup Drafting Views"))
            {
                transaction.Start();
                foreach (var view in matches)
                    doc.Delete(view.Id);
                var status = transaction.Commit();
                if (status != TransactionStatus.Committed)
                    return Fail($"Cleanup was not committed ({status}).");
            }

            return Ok($"Deleted {matches.Count} drafting view(s).", new JObject
            {
                ["deleted"] = matched,
                ["total"] = matches.Count
            });
        }

        private static IEnumerable<View> FindMatches(Document doc, JObject parameters)
        {
            var requestedIds = parameters["viewIds"] as JArray;
            var idSet = requestedIds == null
                ? null
                : new HashSet<long>(requestedIds.Select(t => t.Value<long>()));
            var nameContains = parameters.Value<string>("nameContains");
            if (string.IsNullOrWhiteSpace(nameContains)) nameContains = null;

            return new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(v => !v.IsTemplate && v.ViewType == ViewType.DraftingView)
                .Where(v => idSet == null || idSet.Contains(v.Id.GetValue()))
                .Where(v => nameContains == null || v.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }
}
