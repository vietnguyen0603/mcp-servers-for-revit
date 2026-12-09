using RegisterGeometry;
using TUnit.Assertions;
using TUnit.Core;

namespace RegisterGeometry.Tests;

public class RecordQueryTests
{
    private sealed class Item
    {
        public Item(string key, string mark, double? value)
        {
            Key = key;
            Mark = mark;
            Value = value;
        }

        public string Key { get; }
        public string Mark { get; }
        public double? Value { get; }
    }

    [Test]
    public async Task GroupBy_OrdersKeysAndAggregatesValues()
    {
        var items = new[]
        {
            new Item("B", "B.1", 8),
            new Item("A", "A.1", 2),
            new Item("A", "A.2", 4),
            new Item("B", "B.2", null),
        };
        var groups = RecordQuery.GroupBy(items, x => x.Key,
            new Dictionary<string, Func<Item, double?>> { ["value"] = x => x.Value });

        await Assert.That(groups.Select(x => x.Key)).IsEquivalentTo(new[] { "A", "B" });
        await Assert.That(groups[0].Count).IsEqualTo(2);
        await Assert.That(groups[0].Aggregates["value"].Count).IsEqualTo(2);
        await Assert.That(groups[0].Aggregates["value"].Average).IsEqualTo(3);
        await Assert.That(groups[1].Aggregates["value"].Count).IsEqualTo(1);
        await Assert.That(groups[1].Aggregates["value"].Min).IsEqualTo(8);
    }

    [Test]
    public async Task Aggregate_EmptyOrNullValuesHaveNoStatistics()
    {
        var aggregate = RecordQuery.Aggregate(new double?[] { null, null }, x => x);

        await Assert.That(aggregate.Count).IsEqualTo(0);
        await Assert.That(aggregate.Min).IsNull();
        await Assert.That(aggregate.Max).IsNull();
        await Assert.That(aggregate.Average).IsNull();
    }

    [Test]
    public async Task SortByMarkOrdinal_UsesPrefixBeforeDotThenFullMark()
    {
        var items = new[]
        {
            new Item("", "B.2", 0), new Item("", "A.9", 0),
            new Item("", "A.1", 0), new Item("", "A", 0),
        };
        var sorted = RecordQuery.SortByMarkOrdinal(items, x => x.Mark);

        await Assert.That(sorted[0].Mark).IsEqualTo("A");
        await Assert.That(sorted[1].Mark).IsEqualTo("A.1");
        await Assert.That(sorted[2].Mark).IsEqualTo("A.9");
        await Assert.That(sorted[3].Mark).IsEqualTo("B.2");
    }

    [Test]
    public async Task Page_UsesOffsetThenLimit()
    {
        var page = RecordQuery.Page(new[] { 0, 1, 2, 3, 4 }, limit: 2, offset: 1);

        await Assert.That(page[0]).IsEqualTo(1);
        await Assert.That(page[1]).IsEqualTo(2);
    }
}
