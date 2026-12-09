using Autodesk.Revit.DB;
using Nice3point.TUnit.Revit;
using Nice3point.TUnit.Revit.Executors;
using TUnit.Core;
using TUnit.Core.Executors;

namespace RevitMCPCommandSet.Tests.Annotation;

/// <summary>
///     Live checks for the formatting-preserving replacement path used by
///     find_replace_text: the note text is edited through FormattedText so the
///     formatting outside the replaced range survives.
/// </summary>
public class FindReplaceTextTests : RevitApiTest
{
    private const string NoteText = "Misspelled wrod and bold";
    private const string BoldSegment = "bold";

    private static Document _doc;
    private static ViewPlan _floorPlan;
    private static TextNote _note;

    [Before(HookType.Class)]
    [HookExecutor<RevitThreadExecutor>]
    public static void Setup()
    {
        _doc = Application.NewProjectDocument(UnitSystem.Imperial);

        var level = Level.Create(_doc, 0.0);
        var floorPlanType = new FilteredElementCollector(_doc)
            .OfClass(typeof(ViewFamilyType))
            .Cast<ViewFamilyType>()
            .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.FloorPlan);

        using var tx = new Transaction(_doc, "Setup Find Replace Text Test");
        tx.Start();

        _floorPlan = ViewPlan.Create(_doc, floorPlanType.Id, level.Id);

        var options = new TextNoteOptions(_doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType));
        _note = TextNote.Create(_doc, _floorPlan.Id, new XYZ(0, 0, 0), NoteText, options);

        var formatted = _note.GetFormattedText();
        formatted.SetBoldStatus(new TextRange(formatted.GetPlainText().IndexOf(BoldSegment, StringComparison.Ordinal),
            BoldSegment.Length), true);
        _note.SetFormattedText(formatted);

        tx.Commit();
    }

    [After(HookType.Class)]
    [HookExecutor<RevitThreadExecutor>]
    public static void Cleanup()
    {
        _doc?.Close(false);
    }

    [Test]
    public async Task Find_WhenTextIsAbsent_ReturnsEmptyRange()
    {
        var formatted = _note.GetFormattedText();
        var range = formatted.Find("zzz", 0, false, false);

        await Assert.That(range.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Find_WithWholeWord_DoesNotMatchInsideAWord()
    {
        var formatted = _note.GetFormattedText();
        var range = formatted.Find("bol", 0, false, true);

        await Assert.That(range.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Find_CaseInsensitive_MatchesDifferentCasing()
    {
        var formatted = _note.GetFormattedText();

        await Assert.That(formatted.Find("misspelled", 0, false, false).Length).IsEqualTo("Misspelled".Length);
        await Assert.That(formatted.Find("misspelled", 0, true, false).Length).IsEqualTo(0);
    }

    [Test]
    public async Task Replace_PlainSegment_KeepsBoldOnOtherSegments()
    {
        using var tx = new Transaction(_doc, "Replace plain segment");
        tx.Start();

        var formatted = _note.GetFormattedText();
        Replace(formatted, "wrod", "word");
        _note.SetFormattedText(formatted);

        tx.Commit();

        var updated = _note.GetFormattedText();
        await Assert.That(updated.GetPlainText().Contains("Misspelled word and bold")).IsTrue();
        await Assert.That(updated.GetBoldStatus(BoldRange(updated))).IsEqualTo(FormatStatus.All);
    }

    [Test]
    public async Task Replace_BoldSegment_KeepsBold()
    {
        using var tx = new Transaction(_doc, "Replace bold segment");
        tx.Start();

        var formatted = _note.GetFormattedText();
        Replace(formatted, BoldSegment, "strong");
        _note.SetFormattedText(formatted);

        tx.Commit();

        var updated = _note.GetFormattedText();
        await Assert.That(updated.GetPlainText().Contains("Misspelled wrod and strong")).IsTrue();
        await Assert.That(updated.GetBoldStatus(BoldRange(updated))).IsEqualTo(FormatStatus.All);
    }

    [Test]
    public async Task Replace_MultipleOccurrences_ReplacesEveryOccurrence()
    {
        var options = new TextNoteOptions(_doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType));

        using var tx = new Transaction(_doc, "Replace multiple occurrences");
        tx.Start();

        var note = TextNote.Create(_doc, _floorPlan.Id, new XYZ(10, 0, 0), "aaa aaa aaa", options);
        var formatted = note.GetFormattedText();
        Replace(formatted, "aaa", "b");
        note.SetFormattedText(formatted);

        tx.Commit();

        await Assert.That(note.GetFormattedText().GetPlainText().Contains("b b b")).IsTrue();
    }

    private static TextRange BoldRange(FormattedText formatted)
    {
        var index = formatted.GetPlainText().IndexOf(BoldSegment, StringComparison.Ordinal);
        return new TextRange(index, BoldSegment.Length);
    }

    /// <summary>Mirrors the handler: capture the range formatting, replace, then re-apply it.</summary>
    private static void Replace(FormattedText formatted, string find, string replace)
    {
        var index = 0;
        while (true)
        {
            var range = formatted.Find(find, index, false, false);
            if (range.Length <= 0)
                return;

            var bold = formatted.GetBoldStatus(range) == FormatStatus.All;
            var italic = formatted.GetItalicStatus(range) == FormatStatus.All;
            var underline = formatted.GetUnderlineStatus(range) == FormatStatus.All;

            formatted.SetPlainText(range, replace);

            var replaced = new TextRange(range.Start, replace.Length);
            formatted.SetBoldStatus(replaced, bold);
            formatted.SetItalicStatus(replaced, italic);
            formatted.SetUnderlineStatus(replaced, underline);

            index = range.Start + replace.Length;
        }
    }
}
