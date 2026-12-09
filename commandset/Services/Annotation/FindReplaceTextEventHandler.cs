using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Services.DataExtraction.Query;
using RevitMCPCommandSet.Utils;

namespace RevitMCPCommandSet.Services.Annotation
{
    /// <summary>
    ///     Formatting-preserving find and replace over TextNotes. Each match is
    ///     replaced through the note's FormattedText so the formatting around
    ///     the replaced range survives. Grouped notes are edited through their
    ///     group members, which the API exposes as ordinary elements; the API
    ///     has no group edit scope, so no ungroup/regroup round trip is needed.
    /// </summary>
    public class FindReplaceTextEventHandler : JsonParameterEventHandler
    {
        private const int MaxTextLength = 1024;
        private const int MaxInlineNotes = 500;

        public override string GetName() => "Find and Replace Text";

        protected override AIResult<object> Run(UIDocument uiDoc, JObject parameters)
        {
            if (uiDoc?.Document == null)
                return Fail("No active Revit document.");

            return Execute(uiDoc.Document, uiDoc.ActiveView, parameters);
        }

        private static AIResult<object> Execute(Document activeDocument, View activeView, JObject parameters)
        {
            var find = parameters.Value<string>("find");
            if (string.IsNullOrEmpty(find))
                throw new ArgumentException("'find' must be a non-empty string.");
            if (find.Length > MaxTextLength)
                throw new ArgumentException($"'find' must be at most {MaxTextLength} characters.");

            var replace = parameters.Value<string>("replace") ?? string.Empty;
            if (replace.Length > MaxTextLength)
                throw new ArgumentException($"'replace' must be at most {MaxTextLength} characters.");

            // Revit separates paragraphs with a carriage return; a plain newline would never match.
            find = Normalize(find);
            replace = Normalize(replace);

            var caseSensitive = parameters.Value<bool?>("caseSensitive") ?? false;
            var wholeWord = parameters.Value<bool?>("wholeWord") ?? false;
            var includeGrouped = parameters.Value<bool?>("includeGrouped") ?? true;
            var dryRun = parameters.Value<bool?>("dryRun") ?? true;
            var maxReplacements = parameters.Value<int?>("maxReplacements") ?? 5000;
            if (maxReplacements < 1)
                throw new ArgumentException("'maxReplacements' must be at least 1.");

            var document = ResolveDocument(activeDocument, parameters);
            if (document.IsFamilyDocument)
                throw new ArgumentException("find_replace_text applies to model documents only.");

            var scope = parameters["scope"];
            if (scope != null && scope.Type != JTokenType.Object)
                throw new ArgumentException("'scope' must be an object.");
            var scopeObject = scope as JObject;

            var allViews = scopeObject?.Value<bool?>("allViews") ?? false;
            var views = ResolveViews(document, scopeObject);
            if (views.Count == 0 && !allViews)
            {
                if (!ReferenceEquals(document, activeDocument))
                    throw new ArgumentException(
                        "'scope' is required when the target document is not the active document.");
                if (activeView == null)
                    throw new ArgumentException("The active document has no active view; pass 'scope'.");
                views.Add(activeView);
            }

            var targets = CollectTargets(document, views, allViews, includeGrouped);
            var stopwatch = Stopwatch.StartNew();
            var builder = new BatchWriteResultBuilder();
            var notes = new List<JObject>();
            var truncated = false;
            var replacementCount = 0;
            var remaining = maxReplacements;

            if (dryRun)
            {
                foreach (var target in targets)
                {
                    if (remaining <= 0)
                    {
                        truncated = true;
                        break;
                    }

                    var note = target.Note;
                    if (note == null || !note.IsValidObject)
                        continue;

                    FormattedText formatted;
                    try
                    {
                        formatted = note.GetFormattedText();
                    }
                    catch (Exception ex)
                    {
                        builder.AddFailed(note.Id.GetValue(), ex.Message);
                        continue;
                    }

                    var before = formatted.GetPlainText();
                    Replace(formatted, find, replace, caseSensitive, wholeWord, remaining,
                        out var applied, out var limitReached);
                    if (applied == 0)
                        continue;

                    remaining -= applied;
                    truncated |= limitReached;
                    replacementCount += applied;
                    builder.Matched++;
                    notes.Add(NoteResult(document, target, before, formatted.GetPlainText(), applied));
                }
            }
            else
            {
                using (var group = new TransactionGroup(document, "Find and replace text"))
                {
                    group.Start();
                    var transaction = new Transaction(document, "Find and replace text");
                    try
                    {
                        var options = transaction.GetFailureHandlingOptions();
                        options.SetFailuresPreprocessor(new BatchWriteFailuresPreprocessor());
                        options.SetClearAfterRollback(true);
                        transaction.SetFailureHandlingOptions(options);
                        transaction.Start();

                        foreach (var target in targets)
                        {
                            if (remaining <= 0)
                            {
                                truncated = true;
                                break;
                            }

                            var note = target.Note;
                            if (note == null || !note.IsValidObject)
                                continue;

                            using (var subTransaction = new SubTransaction(document))
                            {
                                subTransaction.Start();
                                try
                                {
                                    var formatted = note.GetFormattedText();
                                    var before = formatted.GetPlainText();
                                    Replace(formatted, find, replace, caseSensitive, wholeWord, remaining,
                                        out var applied, out var limitReached);
                                    if (applied == 0)
                                    {
                                        subTransaction.Commit();
                                        continue;
                                    }

                                    note.SetFormattedText(formatted);
                                    subTransaction.Commit();

                                    remaining -= applied;
                                    replacementCount += applied;
                                    truncated |= limitReached;
                                    builder.Matched++;
                                    builder.AddApplied();
                                    // re-read from the note: the recycled FormattedText is stale after commit
                                    var after = note.GetFormattedText().GetPlainText();
                                    notes.Add(NoteResult(document, target, before, after, applied));
                                }
                                catch (Exception ex)
                                {
                                    if (subTransaction.HasStarted())
                                        subTransaction.RollBack();
                                    builder.AddFailed(note.Id.GetValue(), ex.Message);
                                }
                            }
                        }

                        var status = transaction.Commit();
                        if (status != TransactionStatus.Committed)
                            throw new InvalidOperationException($"Transaction was not committed ({status}).");

                        group.Assimilate();
                    }
                    catch (Exception)
                    {
                        if (transaction.HasStarted())
                            transaction.RollBack();
                        if (group.HasStarted())
                            group.RollBack();
                        throw;
                    }
                }
            }

            stopwatch.Stop();

            var failed = builder.Build(stopwatch.ElapsedMilliseconds)["failed"] as JArray ?? new JArray();
            var inlineNotes = notes.Take(MaxInlineNotes).ToList();
            var notesOmitted = notes.Count - inlineNotes.Count;
            truncated |= notesOmitted > 0;

            var response = new JObject
            {
                ["success"] = failed.Count == 0,
                ["dryRun"] = dryRun,
                ["matched"] = builder.Matched,
                ["replaced"] = dryRun ? 0 : builder.Applied,
                ["truncated"] = truncated,
                ["notes"] = new JArray(inlineNotes),
                ["failed"] = failed,
                ["occurrences"] = replacementCount,
                ["durationMs"] = stopwatch.ElapsedMilliseconds,
                ["document"] = document.Title,
                ["scope"] = new JObject
                {
                    ["allViews"] = allViews,
                    ["viewIds"] = new JArray(views.Select(v => v.Id.GetValue()))
                },
                ["groupedPath"] = "group members edited in place"
            };
            if (notesOmitted > 0)
                response["notesOmitted"] = notesOmitted;

            var outFile = WriteReport(document, parameters, response, notes, failed);
            if (outFile != null)
                response["outFile"] = outFile;

            var message = dryRun
                ? $"Found {builder.Matched} matching note(s) with {replacementCount} occurrence(s)."
                : $"Replaced {replacementCount} occurrence(s) in {builder.Applied} note(s).";
            return Ok(message, response);
        }

        /// <summary>
        ///     Replaces every occurrence of <paramref name="find" /> with <paramref name="replace" />,
        ///     one range at a time, keeping the formatting of the replaced range.
        /// </summary>
        private static void Replace(FormattedText formatted, string find, string replace, bool caseSensitive,
            bool wholeWord, int budget, out int applied, out bool limitReached)
        {
            applied = 0;
            limitReached = false;
            var index = 0;

            while (applied < budget)
            {
                var range = formatted.Find(find, index, caseSensitive, wholeWord);
                if (range == null || range.Length <= 0 || range.Start < 0)
                    break;

                var bold = IsBold(formatted, range);
                var italic = IsItalic(formatted, range);
                var underline = IsUnderline(formatted, range);

                formatted.SetPlainText(range, replace);
                if (replace.Length > 0)
                {
                    var replaced = new TextRange(range.Start, replace.Length);
                    formatted.SetBoldStatus(replaced, bold);
                    formatted.SetItalicStatus(replaced, italic);
                    formatted.SetUnderlineStatus(replaced, underline);
                }

                applied++;
                index = range.Start + replace.Length;
            }

            if (applied >= budget)
            {
                var extra = formatted.Find(find, index, caseSensitive, wholeWord);
                limitReached = extra != null && extra.Length > 0 && extra.Start >= 0;
            }
        }

        private static bool IsBold(FormattedText formatted, TextRange range) =>
            Resolve(formatted.GetBoldStatus(range), range, r => formatted.GetBoldStatus(r)) == FormatStatus.All;

        private static bool IsItalic(FormattedText formatted, TextRange range) =>
            Resolve(formatted.GetItalicStatus(range), range, r => formatted.GetItalicStatus(r)) == FormatStatus.All;

        private static bool IsUnderline(FormattedText formatted, TextRange range) =>
            Resolve(formatted.GetUnderlineStatus(range), range, r => formatted.GetUnderlineStatus(r)) == FormatStatus.All;

        /// <summary>A mixed range takes the status of its first character.</summary>
        private static FormatStatus Resolve(FormatStatus status, TextRange range, Func<TextRange, FormatStatus> getter)
        {
            if (status != FormatStatus.Mixed)
                return status;
            try
            {
                return getter(new TextRange(range.Start, 1)) == FormatStatus.All ? FormatStatus.All : FormatStatus.None;
            }
            catch (Exception)
            {
                return FormatStatus.None;
            }
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\r").Replace("\n", "\r");

        private static Document ResolveDocument(Document activeDocument, JObject parameters)
        {
            var title = parameters.Value<string>("document");
            if (string.IsNullOrWhiteSpace(title))
                return activeDocument;

            var matches = activeDocument.Application.Documents.Cast<Document>()
                .Where(d => d.Title.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(d => d.Title, StringComparer.Ordinal)
                .ToList();
            if (matches.Count == 0)
                throw new ArgumentException($"No open document title contains '{title}'.");
            return matches[0];
        }

        private static List<View> ResolveViews(Document document, JObject scope)
        {
            var views = new List<View>();
            if (scope == null)
                return views;

            var single = scope.Value<long?>("viewId");
            if (single.HasValue)
                views.Add(RequireView(document, single.Value));

            if (scope["viewIds"] is JArray many)
                foreach (var token in many)
                {
                    if (token.Type != JTokenType.Integer)
                        throw new ArgumentException("'scope.viewIds' must be an array of view ids.");
                    var view = RequireView(document, token.Value<long>());
                    if (!views.Any(v => v.Id.GetValue() == view.Id.GetValue()))
                        views.Add(view);
                }

            return views;
        }

        private static View RequireView(Document document, long id)
        {
            var view = document.GetElement(id.ToRevitElementId()) as View;
            if (view == null || view.IsTemplate)
                throw new ArgumentException($"View {id} was not found in '{document.Title}'.");
            return view;
        }

        private static List<NoteTarget> CollectTargets(Document document, List<View> views, bool allViews,
            bool includeGrouped)
        {
            var targets = new Dictionary<long, NoteTarget>();
            var requested = new HashSet<long>(views.Select(v => v.Id.GetValue()));

            void Add(TextNote note, IEnumerable<long> viewIds, bool grouped)
            {
                var id = note.Id.GetValue();
                if (!targets.TryGetValue(id, out var target))
                {
                    target = new NoteTarget { Note = note };
                    targets[id] = target;
                }

                foreach (var viewId in viewIds)
                    if (viewId > 0 && !target.ViewIds.Contains(viewId))
                        target.ViewIds.Add(viewId);
                if (grouped)
                    target.Grouped = true;
            }

            if (allViews)
                foreach (var note in new FilteredElementCollector(document).OfClass(typeof(TextNote)).Cast<TextNote>())
                    Add(note, new[] { note.OwnerViewId.GetValue() }, false);
            else
                foreach (var view in views)
                    foreach (var note in new FilteredElementCollector(document, view.Id).OfClass(typeof(TextNote))
                                 .Cast<TextNote>())
                        Add(note, new[] { note.OwnerViewId.GetValue() }, false);

            if (includeGrouped)
            {
                var groups = new FilteredElementCollector(document).OfClass(typeof(Group)).Cast<Group>().ToList();
                var viewsByType = new Dictionary<long, List<long>>();
                foreach (var group in groups)
                {
                    var typeId = group.GroupType?.Id.GetValue() ?? 0;
                    if (!viewsByType.TryGetValue(typeId, out var list))
                    {
                        list = new List<long>();
                        viewsByType[typeId] = list;
                    }

                    var owner = group.OwnerViewId.GetValue();
                    if (owner > 0 && !list.Contains(owner))
                        list.Add(owner);
                }

                foreach (var group in groups)
                {
                    var typeId = group.GroupType?.Id.GetValue() ?? 0;
                    var groupViews = viewsByType.TryGetValue(typeId, out var list) ? list : new List<long>();
                    if (!allViews && !groupViews.Any(requested.Contains))
                        continue;

                    foreach (var memberId in group.GetMemberIds())
                        if (document.GetElement(memberId) is TextNote note)
                            Add(note, groupViews, true);
                }
            }

            return targets.Values.OrderBy(t => t.Note.Id.GetValue()).ToList();
        }

        private static JObject NoteResult(Document document, NoteTarget target, string before, string after,
            int occurrences)
        {
            var viewId = target.ViewIds.FirstOrDefault();
            var view = viewId > 0 ? document.GetElement(viewId.ToRevitElementId()) as View : null;
            return new JObject
            {
                ["elementId"] = target.Note.Id.GetValue(),
                ["viewId"] = viewId > 0 ? viewId : null,
                ["viewName"] = view?.Name ?? "(group)",
                ["before"] = before,
                ["after"] = after,
                ["occurrences"] = occurrences,
                ["grouped"] = target.Grouped,
                ["viewIds"] = new JArray(target.ViewIds)
            };
        }

        private static string WriteReport(Document document, JObject parameters,
            JObject response, List<JObject> notes, JArray failed)
        {
            var path = parameters.Value<string>("outFile");
            if (string.IsNullOrWhiteSpace(path))
                return null;
            if (!Path.IsPathRooted(path))
                throw new ArgumentException("outFile must be an absolute path.");
            path = Path.GetFullPath(path);
            ExportElementDataEventHandler.EnsureSafePath(path, document);

            var report = new JObject
            {
                ["success"] = response["success"],
                ["dryRun"] = response["dryRun"],
                ["matched"] = response["matched"],
                ["replaced"] = response["replaced"],
                ["truncated"] = response["truncated"],
                ["occurrences"] = response["occurrences"],
                ["durationMs"] = response["durationMs"],
                ["document"] = response["document"],
                ["scope"] = response["scope"],
                ["notes"] = new JArray(notes),
                ["failed"] = failed
            };

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonConvert.SerializeObject(report, Formatting.Indented), new UTF8Encoding(true));
            return path;
        }

        private sealed class NoteTarget
        {
            public TextNote Note { get; set; }
            public List<long> ViewIds { get; } = new List<long>();
            public bool Grouped { get; set; }
        }
    }
}
