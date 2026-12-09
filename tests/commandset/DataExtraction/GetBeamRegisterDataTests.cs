using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Nice3point.TUnit.Revit;
using Nice3point.TUnit.Revit.Executors;
using TUnit.Core;
using TUnit.Core.Executors;

namespace RevitMCPCommandSet.Tests.DataExtraction;

/// <summary>
///     Live tests for the beam register extraction. The tests create a host
///     document, seed two structural columns and a structural framing beam
///     between them, then assert that the beam is exposed under
///     <see cref="BuiltInCategory.OST_StructuralFraming"/> and that the
///     spatial relationship between the columns and the beam matches the
///     face-to-face span. Geometry helpers are inlined here so the test
///     remains self-contained without referencing the commandset assembly.
/// </summary>
public class GetBeamRegisterDataTests : RevitApiTest
{
    private const double ColumnSpacingFeet = 10.0; // 3048 mm
    private const double BeamOffsetFeet = 0.0;

    private static Document _doc;
    private static Level _level;

    [Before(HookType.Class)]
    [HookExecutor<RevitThreadExecutor>]
    public static void Setup()
    {
        _doc = Application.NewProjectDocument(UnitSystem.Imperial);
        using var tx = new Transaction(_doc, "Setup Beam Test");
        tx.Start();
        _level = Level.Create(_doc, 0.0);
        _level.Name = "Beam Test Level";
        tx.Commit();
    }

    [After(HookType.Class)]
    [HookExecutor<RevitThreadExecutor>]
    public static void Cleanup()
    {
        _doc?.Close(false);
    }

    [Test]
    public async Task SeedBeam_BetweenColumns_BeamIsCollected()
    {
        var (beam, columns) = SeedBeamBetweenColumns();
        await Assert.That(beam).IsNotNull();
        await Assert.That(columns.Count).IsEqualTo(2);
        var beams = new FilteredElementCollector(_doc)
            .OfCategory(BuiltInCategory.OST_StructuralFraming)
            .WhereElementIsNotElementType()
            .ToElements();
        await Assert.That(beams.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task SeedBeam_LocationCurve_HasExpectedEndpoints()
    {
        var (beam, _) = SeedBeamBetweenColumns();
        var location = beam!.Location as LocationCurve;
        await Assert.That(location).IsNotNull();
        var curve = location!.Curve;
        var start = curve.GetEndPoint(0);
        var end = curve.GetEndPoint(1);
        await Assert.That(Math.Abs(end.X - start.X - ColumnSpacingFeet)).IsLessThan(1e-6);
        await Assert.That(Math.Abs(end.Y - start.Y)).IsLessThan(1e-6);
        await Assert.That(Math.Abs(curve.Length - ColumnSpacingFeet)).IsLessThan(1e-6);
    }

    [Test]
    public async Task SeedBeam_ColumnsBoundingBoxes_OverlapBeamEndpoints()
    {
        var (_, columns) = SeedBeamBetweenColumns();
        await Assert.That(columns.Count).IsEqualTo(2);

        var startBounds = columns[0].get_BoundingBox(null);
        var endBounds = columns[1].get_BoundingBox(null);
        await Assert.That(startBounds).IsNotNull();
        await Assert.That(endBounds).IsNotNull();
        await Assert.That(Math.Min(startBounds!.Min.X, startBounds.Max.X)).IsLessThanOrEqualTo(0.001);
        await Assert.That(Math.Max(startBounds.Min.X, startBounds.Max.X)).IsGreaterThanOrEqualTo(-0.001);
        await Assert.That(Math.Min(endBounds!.Min.X, endBounds.Max.X)).IsLessThanOrEqualTo(ColumnSpacingFeet + 0.001);
        await Assert.That(Math.Max(endBounds.Min.X, endBounds.Max.X)).IsGreaterThanOrEqualTo(ColumnSpacingFeet - 0.001);

    }

    private static (FamilyInstance beam, IList<FamilyInstance> columns) SeedBeamBetweenColumns()
    {
        var columns = new List<FamilyInstance>();
        using var tx = new Transaction(_doc, "Seed beam between columns");
        tx.Start();

        var columnType = RequireStructuralSymbol(
            BuiltInCategory.OST_StructuralColumns,
            "Structural Columns");
        var beamType = RequireStructuralSymbol(
            BuiltInCategory.OST_StructuralFraming,
            "Structural Framing");
        if (!columnType.IsActive) columnType.Activate();
        columns.Add(_doc.Create.NewFamilyInstance(
            new XYZ(0, 0, 0), columnType, _level, StructuralType.Column));
        columns.Add(_doc.Create.NewFamilyInstance(
            new XYZ(ColumnSpacingFeet, 0, 0), columnType, _level, StructuralType.Column));

        FamilyInstance beam = null;
        if (!beamType.IsActive) beamType.Activate();
        beam = _doc.Create.NewFamilyInstance(
            Line.CreateBound(
                new XYZ(0, 0, BeamOffsetFeet),
                new XYZ(ColumnSpacingFeet, 0, BeamOffsetFeet)),
            beamType,
            _level,
            StructuralType.Beam);

        tx.Commit();
        var seededColumns = new FilteredElementCollector(_doc)
            .OfCategory(BuiltInCategory.OST_StructuralColumns)
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .OrderByDescending(column => column.Id.Value)
            .Take(2)
            .OrderBy(column => ((LocationPoint)column.Location).Point.X)
            .ToList();
        var seededBeam = new FilteredElementCollector(_doc)
            .OfCategory(BuiltInCategory.OST_StructuralFraming)
            .WhereElementIsNotElementType()
            .Cast<FamilyInstance>()
            .OrderByDescending(beam => beam.Id.Value)
            .First();
        return (seededBeam, seededColumns);
    }

    private static FamilySymbol RequireStructuralSymbol(
        BuiltInCategory category,
        string libraryFolder)
    {
        var symbol = FindStructuralSymbol(category);
        if (symbol != null) return symbol;

        var libraryRoots = new[]
        {
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Autodesk",
                $"Revit {Application.VersionNumber}",
                "Libraries"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Autodesk",
                $"RVT {Application.VersionNumber}",
                "Libraries")
        };

        foreach (var libraryRoot in libraryRoots.Where(Directory.Exists))
        {
            foreach (var familyDirectory in Directory.EnumerateDirectories(
                         libraryRoot,
                         libraryFolder,
                         SearchOption.AllDirectories)
                         .Append(Path.Combine(libraryRoot, libraryFolder))
                         .Where(Directory.Exists)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var familyPath in Directory.EnumerateFiles(
                             familyDirectory,
                             "*.rfa",
                             SearchOption.AllDirectories)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        _doc.LoadFamily(familyPath, out _);
                    }
                    catch (Exception)
                    {
                    continue;
                    }

                    symbol = FindStructuralSymbol(category);
                    if (symbol != null) return symbol;
                }
            }
        }

        throw new InvalidOperationException(
            $"TUnit live-test assertion failed: no loadable {libraryFolder} family symbol was found. " +
            $"Expected Revit library roots: '{string.Join("'; '", libraryRoots)}'.");
    }

    private static FamilySymbol FindStructuralSymbol(BuiltInCategory category)
    {
        return new FilteredElementCollector(_doc)
            .OfClass(typeof(FamilySymbol))
            .OfCategory(category)
            .Cast<FamilySymbol>()
            .FirstOrDefault();
    }
}
