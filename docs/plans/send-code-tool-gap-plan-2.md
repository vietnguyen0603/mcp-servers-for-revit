# Implementation plan — Phase 2: robustness, text QA, and document/family tools

Source analysis (three corpora, all 2026-12-09):

- `docs/ref/Revit_MCP_send_code_sessions_summary_CPhuc.md` — 8 sessions, **1,132** `send_code` calls + 383 `capture_view`, residential ADU / townhouse documentation (Nov–Dec 2026).
- `docs/ref/Revit_MCP_send_code_summary_AHung-1.md` — 11 sessions, **437** `send_code` calls, structural export + pile/beam drafting (VN2000, ETABS reconcile).
- `docs/ref/Revit_MCP_send_code_summary_AHung-2.md` — AMDN pile-cap / staircase / steel-roof model, **5,128** `send_code` calls (~9% failed: 115 timeouts, ~155 compile, ~205 runtime), the largest single corpus.

Phase 1 (`send-code-tool-gap-plan.md`, shipped 2026-12-09) banked the generic read/export/split/transform/view/IFC gaps (~85% of the first corpus). This Phase 2 targets what remains after a 26-tool capability audit: **the robustness holes that cause the timeouts**, and the **drafting/QA patterns** the corpora kept hand-coding.

---

## Audit findings (26-tool baseline, 2026-12-09)

Confirmed present and adequate — do **not** rebuild:

- Bulk write with per-item sub-transactions: `DocumentationUtils.RunBatch` (`commandset/Utils/DocumentationUtils.cs:168`) attaches `WarningSwallower` (`:243`) + `SetClearAfterRollback`. Covers `create_text_note`, `create_dimensions`, `place_viewport`, `align_viewports`, `update_sheets`, `modify_levels`, `load_family`, `rename_families_types`, `layout_detail_sheet`, `copy_view_contents`.
- Shared warning-swallowing preprocessor `BatchWriteFailuresPreprocessor` (`commandset/Utils/BatchWriteSupport.cs:6`) — already used by the Phase 1 tools (`modify_views`, `split_element`, `transform_elements`).
- Cross-open-document copy already works: `copy_view_contents` (`sourceDocumentTitle`, `CopyViewContentsEventHandler.cs:22`) and `copy_drafting_views`. Document enumeration exists at `QueryElementsEventHandler.cs:110`.
- Configurable port already exists: `plugin/Configuration/ServiceSettings.cs:20` (`Port = 8080`), read at `plugin/Core/SocketService.cs:95`.
- Paged query + CSV/JSON export with path sandbox: `query_elements` / `export_element_data` (Phase 1).

Confirmed **gaps** (the reason for this plan):

1. **No failure preprocessor** on `send_code_to_revit`, `tag_elements`, `modify_annotations`, `dimension_elements` → a modal warning stalls every later call (the #1 timeout source; AHung-2 lost 07:31→08:15 to one dialog).
2. **No session identity / UI state**: zero matches for `Environment.UserName`, pid, or modal-dialog state anywhere; "which Revit am I in" is unanswerable (AHung-2 bound to a colleague's stale session).
3. **No formatting-preserving text find/replace**: `modify_annotations.setText` replaces the whole note and loses formatting (`modify_annotations.ts:53`); the `GetFormattedText`/`SetPlainText(range)`/`SetFormattedText` path exists only internally (`TextNoteStyling.cs:150,199`, `LayoutDetailSheetGridEventHandler.cs:500,529`). Spell-check was the single most repeated QA task across CPhuc (5 sessions) and AHung-1.
4. **No document-to-document compare**: AHung-1 #5 (~25 calls) and the whole P370 session diffed two open models by hand.
5. **No family edit/reload path**: `load_family` only loads; the corpus repeatedly did `EditFamily → SetFormula/SetParameter → SaveAs → LoadFamily(IFamilyLoadOptions)` (CPhuc #7, AHung-1 #12, AHung-2 #14).
6. **`capture_view` never deactivates an activated viewport/sheet** (`CaptureViewEventHandler.cs:121` zooms but does not `Deactivate`) → it captured the activated viewport instead of the requested view (AHung-2).
7. **Unused helper**: `DeleteWarningSuperUtils` (`commandset/Utils/DeleteWarningSuperUtils.cs:26`) has zero references.

---

## Global contracts (inherited from Phase 1)

The Phase 1 contracts apply unchanged: three-place name identity (TS facade `server/src/tools/<name>.ts` + `command.json` `commands[]` + C# `CommandName`), mm on the wire (`FeetPerMm = 1/304.8`), catalog entry in `server/src/catalog/toolManifest.ts`, Zod at the TS boundary re-validated in the handler, read-only extraction opens **no** transaction, writes go through the external-event path on the Revit main thread with one `TransactionGroup` per call, bulk writes default `dryRun: true` and return `{ success, matched, applied, failed, durationMs }` via `BatchWriteResultBuilder`, deterministic ordering, Revit 2020–2026 compatibility (net48 for 2020–2024, net8 for 2025–2026).

Phase 2 additions:

- Every **new write tool** must attach `BatchWriteFailuresPreprocessor` (or `RunBatch`) — no bare `new Transaction`.
- Every **new read tool** that can return a large payload must offer an `outFile` (path sandboxed like `export_element_data`: user profile / temp / active project folder) and a hard cap with a `truncated` flag.
- Reuse, do not duplicate: `ElementQueryService`, `BatchWriteSupport`, `DocumentationUtils.RunBatch`, the `TextNoteStyling` formatted-text path, and `ModelSelectionUtils` level/parameter resolution.

---

## Workstream A — Robustness (fixes/extensions, no new tool names)

These remove the failure modes that corrupt every other workflow. They are prerequisites for trusting Phase 2's write tools and should land first.

### A1 — `send_code_to_revit` failure policy + dry-run + outFile (extension)

- Add optional inputs to `server/src/tools/send_code_to_revit.ts`:
  - `failurePolicy?: "safe" | "raw"` (default `"safe"`): `"safe"` attaches `BatchWriteFailuresPreprocessor` to the auto transaction (delete warnings, `ProceedWithRollBack` on error) so a modal dialog can never stall the server; `"raw"` keeps today's behaviour for code that manages its own failures.
  - `dryRun?: boolean` (default `false`): when true and `transactionMode:"auto"`, wrap in a transaction and `RollBack` after execution, returning the result without committing (the corpus's calibration/probe pattern).
  - `outFile?: string` (path-sandboxed): when set, the handler writes the full result string to the file and returns only a short summary + path (kills the "1.85 M-char result" failure).
- commandset: extend `ExecuteCodeEventHandler` (`commandset/Commands/ExecuteDynamicCode/ExecuteCodeEventHandler.cs:98`) to attach the preprocessor in auto mode and to honour dry-run/outFile. Keep the `REVIT_MCP_ALLOW_RAW_CODE=1` gate.
- Owners: `lead-commandset` (handler) + `lead-mcp-server` (facade schema).
- Verify: live test runs a write snippet that raises a warning and confirms it does **not** hang; a dry-run snippet leaves `IsModified=false`; a large result routes to `outFile`.

### A2 — Retrofit `BatchWriteFailuresPreprocessor` on the three bare-transaction writers

- `modify_annotations` (`ModifyAnnotationsEventHandler` — parent tx + per-op sub-tx at `:302`), `tag_elements` (`:699`), `dimension_elements` (`CreateDimensionEventHandler.cs:72,169`). Attach the shared preprocessor (or move onto `RunBatch`) so warnings never block. No signature change.
- Owners: `lead-commandset`. Verify: live test each on a snippet that would warn; confirm commit, no dialog.

### A3 — `capture_view`: deactivate activated viewport/sheet before capture

- In `CaptureViewEventHandler` (around `:121`), if an activated viewport or sheet is active, deactivate it (`UIView`/`uidoc` deactivate, or `PostCommand(DeactivateView)`) before capturing the requested `viewId`; keep `restoreActiveView` behaviour. Enforce that `viewId` resolves to a real view (already rejects template/missing). This fixes "captured the wrong view".
- Owners: `lead-commandset` (+ `lead-revit-runtime` if the deactivate path touches the plugin host). Verify: live test with an activated viewport, confirm the requested view is captured.

### A4 — Configurable-port ribbon tooltip (minor)

- `plugin/Core/Application.cs:20` hardcodes the tooltip text "port 8080"; read `ServiceSettings.Port` instead so the UI matches a reconfigured port. Cosmetic, low risk.
- Owner: `lead-revit-runtime`. Verify: build.

---

## Workstream B — New tools

### Tool 8 — `get_revit_session` (read; robustness enabler)

**Purpose**: answer "which Revit am I connected to, and is anything blocking me?" before doing anything else. AHung-2 bound to a colleague's stale Revit and lost ~45 min; modal dialogs are the top timeout cause and are invisible today.

Input: `{ includeOpenDocuments?: boolean = true }`.

Result:

```
{
  success,
  session: {
    machineName, windowsUser, revitUserName (Environment.UserName),
    processId, revitVersionName, revitVersionNumber,
    activeDocument: { title, path, isFamilyDocument, isModel, isRevitLink,
                      isWorkshared, centralTitle?, isModified }
  },
  ui: { activeViewName, activeViewId, activatedViewportOrSheetId?, documentIsModifiable },
  openDocuments?: [ { title, isFamilyDocument, isModel } ]
}
```

Implementation:

- commandset: `Commands/Core/GetRevitSessionCommand.cs` + `Services/Core/GetRevitSessionEventHandler.cs`. Read-only, **no transaction**; timeout 60 000.
- Source: `RevitApplication` (`document.Application`) for `UserName`, `VersionName`, `VersionNumber`, `Documents`; `Process.GetCurrentProcess().Id`; `Environment.MachineName`/`UserName`; active `UIDocument` view + activated viewport/sheet; `document.IsModifiable` / `IsModified`.
- **Honest limitation**: a pending *modal dialog* cannot be reliably detected from inside the API. Report `documentIsModifiable` and the activated viewport as the best available proxies, and say so in the tool description; do not claim dialog detection.
- Facade `server/src/tools/get_revit_session.ts`; catalog `core`, `readOnly: true`.
- Tests: live test asserts the returned pid equals the host Revit process and the active document title matches.
- Owners: `lead-commandset` + `lead-mcp-server`. Smallest, safest tool — ship first.

### Tool 9 — `find_replace_text` (write; top standalone value)

**Purpose**: formatting-preserving find/replace across TextNotes (including text inside model groups), with dry-run and a file report. The single most repeated QA task: CPhuc ran spell-checks over 45–94 notes per session across 5 sessions; AHung-1 #3 (~40 calls). `modify_annotations.setText` loses formatting, so the corpus hand-rolled `GetFormattedText`→`Find`→`SetPlainText(range)`→`SetFormattedText` every time.

Input:

- `scope?: { viewId?, viewIds?, allViews?: boolean }` — where to search; TextNotes are view-specific, so at least one view or `allViews:true` (within the document). Default: active view.
- `document?: string` — open-doc title substring; default active doc.
- `find: string`, `replace: string` (both ≤ 1 KB).
- `caseSensitive?: boolean = false`, `wholeWord?: boolean = false`.
- `includeGrouped?: boolean = true` — also edit TextNotes inside model groups (edit via the group, or ungroup→edit→regroup as the corpus did; report which path was used).
- `dryRun?: boolean = true` — report matches without applying.
- `maxReplacements?: number = 5000` — safety cap.
- `outFile?: string` — path-sandboxed full match/change report.

Result: `{ success, dryRun, matched, replaced, truncated, notes: [ { elementId, viewId, viewName, before, after, occurrences } ], failed: [ { id, reason } ] }`.

Implementation:

- Extract a shared formatting-preserving helper from the internal path (`TextNoteStyling.cs:150,199` / `LayoutDetailSheetGridEventHandler.cs:500,529`): `GetFormattedText()` → `FormattedText.Find(find, start, caseSensitive, wholeWord)` → `SetPlainText(range, replace)` → `SetFormattedText(...)`. One replacement per range; loop until no more matches (bounded by `maxReplacements`).
- One `TransactionGroup`, `BatchWriteFailuresPreprocessor`, per-note try/catch, `BatchWriteResultBuilder`.
- commandset: `Commands/Annotation/FindReplaceTextCommand.cs` + `Services/Annotation/FindReplaceTextEventHandler.cs`; timeout 600 000.
- Facade `find_replace_text.ts`; catalog `annotate`, **not** `readOnly` (writes), `dryRun:true` default.
- Tests: pure range-replacement/whole-word logic if extractable into a testable unit; live test on a TextNote with mixed formatting (bold segment) confirms the bold survives a replace.
- Owners: `lead-commandset` + `lead-mcp-server`.

### Tool 10 — `compare_documents` (read)

**Purpose**: diff two open models (added / removed / changed) keyed on `UniqueId`. AHung-1 #5 (~25 calls) and the entire P370 session compared two open files (`0001` vs `0003`) by hand — missing marks, duplicate marks, openings present in one file only, schedule content.

Input:

- `documentA?: string`, `documentB?: string` — title substrings of two open non-family documents; at least one required (default: first two open models, in order).
- `view?: { nameOrId? }` — optionally restrict to a view resolved **by name in each document**; omit = whole model.
- `categories?: string[]` — restrict categories (reuse `elementFilterShape`).
- `compareParameters?: string[]` — extra parameters to diff per matched element (default: Mark, Type name, category).
- `outFile?: string` — path-sandboxed full diff (large models).

Result: `{ success, documentA, documentB, added: [ { uniqueId, category, mark?, typeName } ], removed: [ ... ], changed: [ { uniqueId, category, field, a, b } ], summary: { addedCount, removedCount, changedCount }, truncated }`.

Implementation:

- Enumerate `RevitApplication.Documents` (pattern at `QueryElementsEventHandler.cs:110`), resolve A and B by title substring; reject if either is a family document or not found.
- Collect elements per document keyed on `UniqueId` (survives across files, unlike ElementId); set-difference for added/removed; for matched pairs diff the configured parameters + (optionally) bounding box in mm.
- Read-only, **no transaction**; timeout 300 000; hard cap on returned rows with `truncated` + `outFile` hint.
- commandset: `Commands/DataExtraction/CompareDocumentsCommand.cs` + `Services/DataExtraction/CompareDocumentsEventHandler.cs`.
- Pure diff/set logic (record-in, record-out, no Autodesk refs) in `commandset/RegisterGeometry/` + unit tests, per the Phase 1 pure-logic convention.
- Facade `compare_documents.ts`; catalog `analyze`/`core`, `readOnly: true`.
- Owners: `lead-commandset` (primary) + `lead-mcp-server` + `staff-register-geometry` (pure diff).

### Tool 11 — `edit_family` (write; highest risk)

**Purpose**: the `EditFamily → SetFormula / set parameter → SaveAs → LoadFamily(IFamilyLoadOptions)` path the corpus used for door descriptions via formula (CPhuc #7), pile-symbol families (AHung-2 #14), and tag families (AHung-1 #12). `load_family` only loads; there is no edit-and-reload tool.

Input:

- `target: { familyNameOrId?, instanceElementId? }` — resolve the `Family` to edit (by family name, family ElementId, or an instance whose symbol to edit); one required.
- `edits?: [ { parameter, kind: "formula" | "set", value } ]` — `formula`: set a family formula expression (string); `set`: set a family/type parameter value. At least one required unless `saveAs` only.
- `saveAs?: { path?, name? }` — optional `SaveAs` to a new family file (the corpus SaveAs'd before reload and deleted the backup after).
- `reloadInto?: { document? }` — reload the edited family back into a host document (default: the current document) via `LoadFamily(doc, IFamilyLoadOptions)` with overwrite.
- `dryRun?: boolean = true`.

Result: `{ success, dryRun, familyName, edits: [ { parameter, kind, before, after } ], savedTo?, reloaded?, failed }`.

Implementation:

- `document.EditFamily(family)` → `FamilyDocument` → `FamilyManager.SetFormula` / set parameter (resolve via `LookupParameter`) → optional `FamilyDocument.SaveAs(path)` → `LoadFamily(hostDoc, new OverwriteLoadOptions())` → `FamilyDocument.Close(false)`.
- `IFamilyLoadOptions` must be a real class (this is a compiled command, not a snippet) — implement `OnFamilyFound`/`OnSharedFamilyFound` returning overwrite.
- **Risk (call out explicitly)**: `EditFamily` opens a family document and changes the active document context; running it inside an external event on the main thread needs care and may not behave like an interactive session. This is the highest-risk tool in Phase 2 — prototype the threading/document-context behaviour first, and if it proves unreliable, ship `dryRun`-only (report the planned edits) and defer the write path.
- commandset: `Commands/Family/EditFamilyCommand.cs` + `Services/Family/EditFamilyEventHandler.cs`; timeout 600 000.
- Facade `edit_family.ts`; catalog `architecture`/`structure` (family), **not** `readOnly`.
- Tests: live test edits one formula on a scratch family and reloads; if threading is unreliable, the live test asserts the dry-run plan only.
- Owners: `lead-commandset` + `lead-mcp-server`.

---

## Phasing and delegation

| Phase | Work | Owner(s) | Parallel? |
|---|---|---|---|
| A (first) | Robustness: A1 `send_code` failure policy, A2 preprocessor retrofit, A3 `capture_view` deactivate, A4 port tooltip | `lead-commandset` (A1–A3), `lead-revit-runtime` (A3 host path, A4), `lead-mcp-server` (A1 facade) | yes, across files |
| B1 | `get_revit_session` (read-only, safest) | `lead-commandset` + `lead-mcp-server` | with A |
| B2 | `find_replace_text` | `lead-commandset` + `lead-mcp-server` | after A2 (shares preprocessor) |
| B3 | `compare_documents` | `lead-commandset` + `staff-register-geometry` (pure diff) + `lead-mcp-server` | independent |
| B4 | `edit_family` | `lead-commandset` + `lead-mcp-server` | last; prototype threading first |

Each lead reports changed files, verification (unit + `dotnet build commandset -c "Debug R24"` and `R25` + `npm test`/`npm run build` + live tests where the host exists), and unresolved risks. Integration contract for every tool: the three-place name identity plus the JSON shapes above.

## Verification gates (per tool, before done)

1. `dotnet test tests/RegisterGeometry.Tests -c Debug` (pure logic, incl. any new `compare_documents` diff tests).
2. `dotnet build commandset -c "Debug R24"` then `-c "Debug R25"` (both TFMs compile; never parallel — NETSDK1005 on shared restore assets).
3. `cd server && npm test && npm run build` (facade + catalog + vitest schema).
4. Live tests under `tests/commandset/` on Revit 2025/2026 where the host exists; otherwise report as an unavailable verification layer.
5. Restart discipline: the MCP facade and the plugin each need their own restart to pick up a rebuild; the plugin loads `RevitMCPCommandSet.dll` from its **private** `Addins/<year>/revit_mcp_plugin/Commands/...` copy — swap it only with Revit closed.

## Risks / open questions

- **`edit_family` threading**: `EditFamily` changes the active document inside an external event; may be unreliable. Mitigation: prototype first; fall back to dry-run-only.
- **`find_replace_text` inside groups**: editing group-member TextNotes may require ungroup→edit→regroup (which changes group membership); report the path taken and default `includeGrouped:true` but allow opt-out.
- **`compare_documents` scale**: whole-model diffs on big shared models can be slow; cap rows, push to `outFile`, and recommend a `view` or `categories` restriction.
- **`get_revit_session` modal-dialog detection**: not reliably available from the API; report proxies only, never claim dialog detection.
- **A1 `outFile` path sandbox**: reuse the `export_element_data` sandbox (profile/temp/project) — do not widen it.
- None of these replaces `send_code_to_revit`; the goal remains shrinking its share. A1 in particular makes the escape hatch safer without removing it.

## Deferred backlog (not in this plan — revisit on evidence)

- Typed-reference dimension create/remap (face-by-normal, `instUid:0:INSTANCE:` prefix, value check + auto-rollback) — extend `create_dimensions`.
- Sheet finishing: `sheet_from_template`, two-phase `renumber_sheets`, `clone_detail` (cap/stair detail to another element).
- Datum extents (grid/level bubbles, 2D vs Model extents) — extend `modify_levels`/`set_grid_display`.
- Schedule → TSV/CSV file export — extend `get_schedule_data` with `path`/`format`.

---

## Phase 2 live-test plan

**Harness:** `.scratch/live-mcp-test/client.mjs` (stdio, single Revit 2025 host).  
**Prerequisite:** Revit 2025 restarted with the new R25 build deployed to `%APPDATA%\Autodesk\Revit\Addins\2025\`. At least one project document open. MCP server started (`node server/build/index.js`).

### Probe 1 — `get_revit_session`

```jsonc
{ "tool": "get_revit_session", "arguments": {} }
```

**Pass:** response contains `revitVersion`, `username`, `activeDocumentTitle`, `openDocumentCount ≥ 1`, no error.  
**Fail:** error or missing fields.

---

### Probe 2 — `find_replace_text` dry run (default `dryRun: true`)

Pick any TextNote text that exists in the active view (e.g. a level name fragment such as `"Level"`).

```jsonc
{
  "tool": "find_replace_text",
  "arguments": {
    "find": "Level",
    "replace": "LVL",
    "scope": "view"
  }
}
```

**Pass:** response reports `matchCount > 0`, `committed: false`, model is unchanged.  
**Fail:** error, `matchCount = 0` when text is known to exist, or model is modified.

---

### Probe 2b — `find_replace_text` real replace (safe path via `send_code_to_revit` undo)

If Probe 2 found matches, run again with `dryRun: false`, then immediately undo in Revit (`Ctrl+Z`).

```jsonc
{
  "tool": "find_replace_text",
  "arguments": {
    "find": "Level",
    "replace": "LVL",
    "scope": "view",
    "dryRun": false
  }
}
```

**Pass:** `committed: true`, `replacedCount` matches the dry-run `matchCount`; Revit `Ctrl+Z` restores originals.  
**Fail:** error or count mismatch.

---

### Probe 3 — `compare_documents` self-diff

```jsonc
{
  "tool": "compare_documents",
  "arguments": {
    "documentTitleA": "<active doc title from Probe 1>",
    "documentTitleB": "<same title>"
  }
}
```

**Pass:** `added: []`, `deleted: []`, `modified: []` (empty diff).  
**Fail:** error or non-empty diff.

---

### Probe 4 — `edit_family` dry run

Pick any loaded family visible in the project (use `get_available_family_types` if unsure of the name).

```jsonc
{
  "tool": "edit_family",
  "arguments": {
    "familyName": "<any loaded family>",
    "dryRun": true
  }
}
```

**Pass:** response contains family parameters / types list; `committed: false`; no Revit dialog opens.  
**Fail:** error or any write attempted.

---

### Probe 5 — `capture_view` viewport-deactivation fix

Open a sheet that has at least one viewport. Double-click to activate a viewport (yellow border in Revit UI), then call:

```jsonc
{
  "tool": "capture_view",
  "arguments": {
    "viewName": "<name of a view placed on a sheet>",
    "format": "png"
  }
}
```

**Pass:** image returned shows the full sheet or view without the viewport activation border; Revit returns to normal sheet view.  
**Fail:** image shows an activated-viewport crop, or Revit remains in activated state after the call.

---

### Probe 6 — `send_code_to_revit` with `dryRun: true`

```jsonc
{
  "tool": "send_code_to_revit",
  "arguments": {
    "code": "return doc.Title;",
    "dryRun": true
  }
}
```

**Pass:** response reports `dryRun: true`, code not executed, no Revit-side effect.  
**Fail:** code is executed or error.

---

### Probe 7 — `send_code_to_revit` with `outFile`

```jsonc
{
  "tool": "send_code_to_revit",
  "arguments": {
    "code": "return doc.Title;",
    "outFile": "%TEMP%\revit_mcp_probe7.txt"
  }
}
```

**Pass:** result also written to the temp file; file content matches the response body.  
**Fail:** error, path-sandbox rejection for a valid temp path, or file not created.

---

### Probe 8 — `send_code_to_revit` `failurePolicy: safe` (default) vs `raw`

Trigger a warning intentionally (e.g. delete an element that has a dependent, then undo):

```jsonc
{
  "tool": "send_code_to_revit",
  "arguments": {
    "code": "...",
    "failurePolicy": "safe"
  }
}
```

**Pass (safe):** warning dismissed automatically, call succeeds without blocking.  
**Pass (raw):** with `failurePolicy: "raw"`, Revit shows its native dialog (expected — not a failure of the tool).

---

### Pass/fail summary table

| Probe | Tool | Key assertion |
|-------|------|---------------|
| 1 | `get_revit_session` | Fields present, no error |
| 2 | `find_replace_text` | `dryRun` default true, counts correct |
| 2b | `find_replace_text` | Real replace commits + undoable |
| 3 | `compare_documents` | Self-diff is empty |
| 4 | `edit_family` | Dry-run only, no write |
| 5 | `capture_view` | Deactivates viewport, correct image |
| 6 | `send_code_to_revit` | `dryRun` skips execution |
| 7 | `send_code_to_revit` | `outFile` written to temp path |
| 8 | `send_code_to_revit` | `failurePolicy: safe` auto-dismisses warning |
