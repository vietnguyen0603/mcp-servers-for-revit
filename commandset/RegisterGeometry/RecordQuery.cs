using System;
using System.Collections.Generic;
using System.Linq;

namespace RegisterGeometry
{
    public sealed class RecordQueryAggregate
    {
        public RecordQueryAggregate(int count, double? min, double? max, double? average)
        {
            Count = count;
            Min = min;
            Max = max;
            Average = average;
        }

        public int Count { get; }
        public double? Min { get; }
        public double? Max { get; }
        public double? Average { get; }
    }

    public sealed class RecordQueryGroup<T>
    {
        public RecordQueryGroup(string key, IReadOnlyList<T> records, IReadOnlyDictionary<string, RecordQueryAggregate> aggregates)
        {
            Key = key;
            Records = records;
            Aggregates = aggregates;
        }

        public string Key { get; }
        public IReadOnlyList<T> Records { get; }
        public int Count => Records.Count;
        public IReadOnlyDictionary<string, RecordQueryAggregate> Aggregates { get; }
    }

    public static class RecordQuery
    {
        public static IReadOnlyList<RecordQueryGroup<T>> GroupBy<T>(
            IEnumerable<T> records,
            Func<T, string> keySelector,
            IReadOnlyDictionary<string, Func<T, double?>>? aggregations = null)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            if (keySelector == null) throw new ArgumentNullException(nameof(keySelector));

            var groups = records.GroupBy(x => keySelector(x) ?? string.Empty, StringComparer.Ordinal)
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(group =>
                {
                    var items = group.ToList();
                    var aggregateResults = new Dictionary<string, RecordQueryAggregate>(StringComparer.Ordinal);
                    if (aggregations != null)
                        foreach (var aggregation in aggregations)
                            aggregateResults[aggregation.Key] = Aggregate(items, aggregation.Value);
                    return new RecordQueryGroup<T>(group.Key, items, aggregateResults);
                })
                .ToList();

            return groups;
        }

        public static RecordQueryAggregate Aggregate<T>(IEnumerable<T> records, Func<T, double?> selector)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            if (selector == null) throw new ArgumentNullException(nameof(selector));
            var values = records.Select(selector).Where(x => x.HasValue).Select(x => x.GetValueOrDefault()).ToList();
            if (values.Count == 0) return new RecordQueryAggregate(0, null, null, null);
            return new RecordQueryAggregate(values.Count, values.Min(), values.Max(), values.Average());
        }

        public static IReadOnlyList<T> SortByMarkOrdinal<T>(IEnumerable<T> records, Func<T, string?> markSelector)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            if (markSelector == null) throw new ArgumentNullException(nameof(markSelector));
            return records.OrderBy(x => MarkPrefix(markSelector(x)), StringComparer.Ordinal)
                .ThenBy(x => markSelector(x) ?? string.Empty, StringComparer.Ordinal)
                .ToList();
        }

        public static IReadOnlyList<T> Page<T>(IEnumerable<T> records, int limit, int offset = 0)
        {
            if (records == null) throw new ArgumentNullException(nameof(records));
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            return records.Skip(offset).Take(limit).ToList();
        }

        public static string MarkPrefix(string? mark)
        {
            if (string.IsNullOrEmpty(mark)) return string.Empty;
            var separator = mark!.IndexOf('.');
            return separator < 0 ? mark : mark.Substring(0, separator);
        }
    }
}
