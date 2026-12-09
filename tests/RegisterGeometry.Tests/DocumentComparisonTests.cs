using RegisterGeometry;
using TUnit.Assertions;
using TUnit.Core;

namespace RegisterGeometry.Tests;

public class DocumentComparisonTests
{
    private static DocumentElementRecord Rec(
        string uniqueId,
        string category,
        string? mark = null,
        string? typeName = null,
        IReadOnlyDictionary<string, string?>? parameters = null)
        => new(uniqueId, category, mark, typeName, parameters);

    private static Dictionary<string, string?> Params(params (string Key, string? Value)[] items)
    {
        var dict = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in items) dict[key] = value;
        return dict;
    }

    [Test]
    public async Task Compare_ReportsAddedAndRemovedKeyedByUniqueId()
    {
        var a = new[] { Rec("u1", "Walls", "A1", "Basic Wall"), Rec("u2", "Walls", "A2", "Basic Wall") };
        var b = new[] { Rec("u2", "Walls", "A2", "Basic Wall"), Rec("u3", "Doors", "D1", "Single Flush") };

        var result = DocumentComparisonEngine.Compare(a, b);

        await Assert.That(result.Added.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "u3" });
        await Assert.That(result.Removed.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "u1" });
        await Assert.That(result.Changed.Count).IsEqualTo(0);
        await Assert.That(result.AddedCount).IsEqualTo(1);
        await Assert.That(result.RemovedCount).IsEqualTo(1);
        await Assert.That(result.ChangedCount).IsEqualTo(0);
    }

    [Test]
    public async Task Compare_AddedRecordCarriesCategoryMarkAndType()
    {
        var result = DocumentComparisonEngine.Compare(
            Array.Empty<DocumentElementRecord>(),
            new[] { Rec("u3", "Doors", "D1", "Single Flush") });

        var added = result.Added.Single();
        await Assert.That(added.UniqueId).IsEqualTo("u3");
        await Assert.That(added.Category).IsEqualTo("Doors");
        await Assert.That(added.Mark).IsEqualTo("D1");
        await Assert.That(added.TypeName).IsEqualTo("Single Flush");
    }

    [Test]
    public async Task Compare_OrdersAddedAndRemovedByUniqueIdOrdinal()
    {
        var a = new[] { Rec("M9", "Walls"), Rec("M2", "Walls") };
        var b = new[] { Rec("M10", "Walls"), Rec("M1", "Walls") };

        var result = DocumentComparisonEngine.Compare(a, b);

        await Assert.That(result.Added.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "M1", "M10" });
        await Assert.That(result.Removed.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "M2", "M9" });
    }

    [Test]
    public async Task Compare_DetectsDefaultFieldChangesOnMatchedElements()
    {
        var a = new[] { Rec("u1", "Walls", "A1", "Basic Wall") };
        var b = new[] { Rec("u1", "Walls", "A9", "Basic Wall") };

        var result = DocumentComparisonEngine.Compare(a, b);

        await Assert.That(result.Changed.Count).IsEqualTo(1);
        var change = result.Changed[0];
        await Assert.That(change.UniqueId).IsEqualTo("u1");
        await Assert.That(change.Category).IsEqualTo("Walls");
        await Assert.That(change.Field).IsEqualTo("Mark");
        await Assert.That(change.ValueA).IsEqualTo("A1");
        await Assert.That(change.ValueB).IsEqualTo("A9");
    }

    [Test]
    public async Task Compare_MatchedPairAcrossCategories_ReportsChangedCategory()
    {
        var a = new[] { Rec("u1", "Walls", "A1", "T1") };
        var b = new[] { Rec("u1", "Structural Framing", "A1", "T1") };

        var result = DocumentComparisonEngine.Compare(a, b);

        await Assert.That(result.Changed.Count).IsEqualTo(1);
        await Assert.That(result.Changed[0].Field).IsEqualTo("Category");
        await Assert.That(result.Changed[0].ValueA).IsEqualTo("Walls");
        await Assert.That(result.Changed[0].ValueB).IsEqualTo("Structural Framing");
    }

    [Test]
    public async Task Compare_IdenticalRecordsProduceNoChanges()
    {
        var a = new[] { Rec("u1", "Walls", "A1", "Basic Wall", Params(("Comments", "ok"))) };
        var b = new[] { Rec("u1", "Walls", "A1", "Basic Wall", Params(("Comments", "ok"))) };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        await Assert.That(result.Added.Count).IsEqualTo(0);
        await Assert.That(result.Removed.Count).IsEqualTo(0);
        await Assert.That(result.Changed.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Compare_CompareParametersAddExtraFieldsBeyondDefaults()
    {
        var a = new[] { Rec("u1", "Walls", "A1", "Basic Wall", Params(("Comments", "old"))) };
        var b = new[] { Rec("u1", "Walls", "A1", "Basic Wall", Params(("Comments", "new"))) };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        await Assert.That(result.Changed.Count).IsEqualTo(1);
        await Assert.That(result.Changed[0].Field).IsEqualTo("Comments");
        await Assert.That(result.Changed[0].ValueA).IsEqualTo("old");
        await Assert.That(result.Changed[0].ValueB).IsEqualTo("new");
    }

    [Test]
    public async Task Compare_MarkStillDiffedWhenCompareParametersProvided()
    {
        var a = new[] { Rec("u1", "Walls", "A1", "Basic Wall", Params(("Comments", "same"))) };
        var b = new[] { Rec("u1", "Walls", "B2", "Basic Wall", Params(("Comments", "same"))) };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        await Assert.That(result.Changed.Select(x => x.Field)).IsEquivalentTo(new[] { "Mark" });
    }

    [Test]
    public async Task Compare_ParameterLookupIsCaseInsensitive()
    {
        var a = new[] { Rec("u1", "Walls", null, null, Params(("comments", "v1"))) };
        var b = new[] { Rec("u1", "Walls", null, null, Params(("COMMENTS", "v2"))) };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        await Assert.That(result.Changed.Count).IsEqualTo(1);
        await Assert.That(result.Changed[0].Field).IsEqualTo("Comments");
    }

    [Test]
    public async Task Compare_MissingParameterIsReportedAsNull()
    {
        var a = new[] { Rec("u1", "Walls", null, null, Params(("Comments", "v1"))) };
        var b = new[] { Rec("u1", "Walls") };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        await Assert.That(result.Changed.Count).IsEqualTo(1);
        await Assert.That(result.Changed[0].ValueA).IsEqualTo("v1");
        await Assert.That(result.Changed[0].ValueB).IsNull();
    }

    [Test]
    public async Task Compare_NullToValueParameterIsReported()
    {
        var a = new[] { Rec("u1", "Walls") };
        var b = new[] { Rec("u1", "Walls", null, null, Params(("Comments", "v2"))) };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        await Assert.That(result.Changed.Count).IsEqualTo(1);
        await Assert.That(result.Changed[0].ValueA).IsNull();
        await Assert.That(result.Changed[0].ValueB).IsEqualTo("v2");
    }

    [Test]
    public async Task Compare_BothParametersNullIsNotAChange()
    {
        var a = new[] { Rec("u1", "Walls") };
        var b = new[] { Rec("u1", "Walls") };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        await Assert.That(result.Changed.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Compare_TypeNameAliasNormalization()
    {
        var a = new[] { Rec("u1", "Walls", null, "Wall A") };
        var b = new[] { Rec("u1", "Walls", null, "Wall B") };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Type name" });

        await Assert.That(result.Changed.Count).IsEqualTo(1);
        await Assert.That(result.Changed[0].Field).IsEqualTo("TypeName");
    }

    [Test]
    public async Task Compare_CategoryFilterLimitsAllDiffSets()
    {
        var a = new[]
        {
            Rec("u1", "Walls", "A1", "T"),
            Rec("u2", "Doors", "D1", "T"),
            Rec("u3", "Doors", "D3", "T"),
        };
        var b = new[]
        {
            Rec("u1", "Walls", "A1", "T"),
            Rec("u4", "Windows", "W1", "T"),
            Rec("u3", "Doors", "D3", "T"),
        };

        var result = DocumentComparisonEngine.Compare(a, b, categories: new[] { "doors" });

        await Assert.That(result.Added.Select(x => x.UniqueId)).IsEquivalentTo(Array.Empty<string>());
        await Assert.That(result.Removed.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "u2" });
        await Assert.That(result.Changed.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Compare_CategoryFilterIsCaseInsensitive()
    {
        var a = new[] { Rec("u2", "Doors", "D1", "T") };
        var b = new[] { Rec("u4", "Windows", "W1", "T") };

        var result = DocumentComparisonEngine.Compare(a, b, categories: new[] { "Doors", "WINDOWS" });

        await Assert.That(result.Added.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "u4" });
        await Assert.That(result.Removed.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "u2" });
    }

    [Test]
    public async Task Compare_EmptyCategoryFilterMeansNoRestriction()
    {
        var a = new[] { Rec("u2", "Doors", "D1", "T") };
        var b = new[] { Rec("u4", "Windows", "W1", "T") };

        var result = DocumentComparisonEngine.Compare(a, b, categories: Array.Empty<string>());

        await Assert.That(result.Added.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "u4" });
        await Assert.That(result.Removed.Select(x => x.UniqueId)).IsEquivalentTo(new[] { "u2" });
    }

    [Test]
    public async Task Compare_WhitespaceParametersIgnored()
    {
        var a = new[] { Rec("u1", "Walls", "A1", "T", Params(("Comments", "v1"))) };
        var b = new[] { Rec("u1", "Walls", "A2", "T", Params(("Comments", "v1"))) };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "  ", "Comments" });

        await Assert.That(result.Changed.Select(x => x.Field)).IsEquivalentTo(new[] { "Mark" });
    }

    [Test]
    public async Task Compare_DuplicateUniqueIdInOneDocumentIsDeterministic()
    {
        var a = new[]
        {
            Rec("u1", "Walls", "A1", "T"),
            Rec("u1", "Walls", "A1", "T"),
        };
        var b = new[] { Rec("u1", "Walls", "B2", "T") };

        var first = DocumentComparisonEngine.Compare(a, b);
        var second = DocumentComparisonEngine.Compare(a, b);

        await Assert.That(first.Changed.Select(x => x.ValueB)).IsEquivalentTo(second.Changed.Select(x => x.ValueB));
        await Assert.That(first.Changed.Count).IsEqualTo(1);
        await Assert.That(first.Changed[0].ValueA).IsEqualTo("A1");
    }

    [Test]
    public async Task Compare_OrdersChangedByUniqueIdThenField()
    {
        var a = new[]
        {
            Rec("u2", "Walls", "A2", "T2", Params(("Comments", "c2"))),
            Rec("u1", "Walls", "A1", "T1", Params(("Comments", "c1"))),
        };
        var b = new[]
        {
            Rec("u2", "Walls", "B2", "T2", Params(("Comments", "d2"))),
            Rec("u1", "Walls", "B1", "T1", Params(("Comments", "d1"))),
        };

        var result = DocumentComparisonEngine.Compare(a, b, compareParameters: new[] { "Comments" });

        var ordered = result.Changed.Select(x => x.UniqueId + ":" + x.Field).ToList();
        await Assert.That(ordered).IsEquivalentTo(new[] { "u1:Mark", "u1:Comments", "u2:Mark", "u2:Comments" });
    }
}
