using System;
using System.Collections.Generic;
using System.Linq;

namespace RegisterGeometry
{
    public sealed class DocumentElementRecord
    {
        public DocumentElementRecord(
            string uniqueId,
            string category,
            string? mark = null,
            string? typeName = null,
            IReadOnlyDictionary<string, string?>? parameters = null)
        {
            if (string.IsNullOrWhiteSpace(uniqueId)) throw new ArgumentException("UniqueId is required.", nameof(uniqueId));
            UniqueId = uniqueId;
            Category = category ?? string.Empty;
            Mark = mark;
            TypeName = typeName;
            Parameters = parameters ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        }

        public string UniqueId { get; }
        public string Category { get; }
        public string? Mark { get; }
        public string? TypeName { get; }
        public IReadOnlyDictionary<string, string?> Parameters { get; }
    }

    public sealed class DocumentComparison
    {
        public DocumentComparison(
            IReadOnlyList<DocumentElementRecord> added,
            IReadOnlyList<DocumentElementRecord> removed,
            IReadOnlyList<DocumentElementChange> changed)
        {
            Added = added;
            Removed = removed;
            Changed = changed;
        }

        public IReadOnlyList<DocumentElementRecord> Added { get; }
        public IReadOnlyList<DocumentElementRecord> Removed { get; }
        public IReadOnlyList<DocumentElementChange> Changed { get; }
        public int AddedCount => Added.Count;
        public int RemovedCount => Removed.Count;
        public int ChangedCount => Changed.Count;
    }

    public sealed class DocumentElementChange
    {
        public DocumentElementChange(string uniqueId, string category, string field, string? valueA, string? valueB)
        {
            UniqueId = uniqueId;
            Category = category;
            Field = field;
            ValueA = valueA;
            ValueB = valueB;
        }

        public string UniqueId { get; }
        public string Category { get; }
        public string Field { get; }
        public string? ValueA { get; }
        public string? ValueB { get; }
    }

    public static class DocumentComparisonEngine
    {
        private static readonly string[] DefaultFields = { "Mark", "TypeName", "Category" };

        public static DocumentComparison Compare(
            IEnumerable<DocumentElementRecord> documentA,
            IEnumerable<DocumentElementRecord> documentB,
            IEnumerable<string>? categories = null,
            IEnumerable<string>? compareParameters = null)
        {
            if (documentA == null) throw new ArgumentNullException(nameof(documentA));
            if (documentB == null) throw new ArgumentNullException(nameof(documentB));

            var categoryFilter = MakeFilter(categories);
            var a = Index(documentA, categoryFilter);
            var b = Index(documentB, categoryFilter);
            var added = b.Keys.Except(a.Keys, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)
                .Select(key => b[key]).ToList();
            var removed = a.Keys.Except(b.Keys, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)
                .Select(key => a[key]).ToList();
            var fields = DefaultFields.ToList();
            if (compareParameters != null)
                fields.AddRange(compareParameters
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(NormalizeField));
            fields = fields.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var changed = new List<DocumentElementChange>();

            foreach (var key in a.Keys.Intersect(b.Keys, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
            {
                var left = a[key];
                var right = b[key];
                foreach (var field in fields)
                {
                    var leftValue = GetValue(left, field);
                    var rightValue = GetValue(right, field);
                    if (!string.Equals(leftValue, rightValue, StringComparison.Ordinal))
                        changed.Add(new DocumentElementChange(key, right.Category, field, leftValue, rightValue));
                }
            }

            return new DocumentComparison(added, removed, changed);
        }

        private static Dictionary<string, DocumentElementRecord> Index(
            IEnumerable<DocumentElementRecord> records, HashSet<string>? categoryFilter)
        {
            return records.Where(x => x != null && (categoryFilter == null || categoryFilter.Contains(x.Category)))
                .GroupBy(x => x.UniqueId, StringComparer.Ordinal)
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.OrderBy(record => record.Category, StringComparer.Ordinal).First(), StringComparer.Ordinal);
        }

        private static HashSet<string>? MakeFilter(IEnumerable<string>? categories)
        {
            if (categories == null) return null;
            var values = categories.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
            return values.Length == 0 ? null : new HashSet<string>(values, StringComparer.OrdinalIgnoreCase);
        }

        private static string NormalizeField(string field)
        {
            var trimmed = field.Trim();
            if (string.Equals(trimmed, "Type name", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "Type", StringComparison.OrdinalIgnoreCase)) return "TypeName";
            return trimmed;
        }

        private static string? GetValue(DocumentElementRecord record, string field)
        {
            if (string.Equals(field, "Mark", StringComparison.OrdinalIgnoreCase)) return record.Mark;
            if (string.Equals(field, "TypeName", StringComparison.OrdinalIgnoreCase)) return record.TypeName;
            if (string.Equals(field, "Category", StringComparison.OrdinalIgnoreCase)) return record.Category;
            if (record.Parameters.TryGetValue(field, out var value)) return value;
            // Extraction layers may build dictionaries with different key casing.
            foreach (var key in record.Parameters.Keys)
                if (string.Equals(key, field, StringComparison.OrdinalIgnoreCase))
                    return record.Parameters[key];
            return null;
        }
    }
}
