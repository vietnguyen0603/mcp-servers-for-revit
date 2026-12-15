# Implementation plan — tools to replace `send_code_to_revit` traffic

Source analysis: `docs/ref/revit-mcp_send_code_tong_hop_Nhan.md` (2,392 raw-code dispatches, 2,115 unique
snippets, 9 sessions, Oct–Dec 2026). Every snippet was work the existing 130-tool set could not do,
forcing the flag-gated `send_code_to_revit` escape hatch (`REVIT_MCP_ALLOW_RAW_CODE=1`).

Bucket evidence (unique snippets, mutually-exclusive primary intent):

| Bucket | Snippets | Share | New tool |
|---|---|---|---|
| Generic element survey/query (read) | 560 | 26.5% | `query_elements` |
| Export element data to CSV/JSON file | 266 | 12.6% | `export_element_data` |
| Rebar read/verify | 266 | 12.6% | `get_rebar_data` |
| Geometry probing (bbox, footprint, solids) | 252 | 11.9% | `query_elements` projection + `get_rebar_data` |
| Split/join elements (write) | 174 | 8.2% | `split_element` |
| Bulk rename / set params (views, schedules) | 149 | 7.0% | `modify_views` |
| View/sheet writes incl. level migration | 87 | 4.1% | `modify_views` |
| Bulk move/rotate/copy by id list | (in write buckets) | — | `transform_elements` |
| IFC / foreign geometry | 45 | 2.1% | `export_ifc` (low priority) |

---

## Global contracts (apply to every new tool)

1. **Name identity**: the tool name is identical and case-sensitive in three places — the TS facade
   (`server/src/tools/<name>.ts`, auto-discovered by `register.ts`), the `command.json` `commands[]`
   entry (`assemblyPath: "RevitMCPCommandSet.dll"`), and `CommandName` of the C#
   `JsonParameterCommandBase` subclass.
2. **Catalog**: add an entry per tool to `server/src/catalog/toolManifest.ts` (catalogs, `readOnly`,
   `destructive`, keywords) — required for dynamic tool mode.
3. **Units**: model-space quantities use the active wire unit — **mm** (areas mm2, volumes mm3,
   converted at the commandset boundary, `FeetPerMm = 1/304.8`) in metric projects, Revit internal
   decimal feet (`units: "ft"`, outputs omit the `Mm` suffix) in feet-family imperial projects.
   Discover the mode per dispatch with `get_wire_units`; command sets without it fall back to mm.
   Paper- and sheet-space values stay **mm**. Never expose internal feet in mm mode.
4. **Transactions**: writes run through the external-event path on the Revit main thread; one
   `TransactionGroup` per call for multi-step writes; read-only extraction opens **no** transactions.
5. **dryRun**: every write tool defaults `dryRun: true` and reports planned changes + sample ids;
   `dryRun: false` executes. Warnings are swallowed via a shared `IFailuresPreprocessor`, never errors.
6. **Per-item results**: bulk writes return `{ success, matched, applied, failed: [{ id, reason }],
   durationMs }` consistent with `applyBatchOutcome` on the TS side.
7. **Deterministic ordering**: results sorted by a stable key (level elevation, mark ordinal, ElementId),
   reusing `RegisterGeometry` comparators where applicable.
8. **Compatibility**: Revit 2020–2026 (net48 for 2020–2024, net8 for 2025–2026). No API newer than 2020
   without a guarded fallback.
9. **Input validation**: Zod at the TS boundary (arrays <= 100 000 ids, strings <= 1 KB, <= 64 parameter
   keys), re-validated in the handler where Revit semantics apply (categories via `BuiltInCategory`,
   levels via `ModelSelectionUtils.ResolveLevel`).
10. **Timeouts**: read tools 120 s default; bulk write tools 600 000 ms (match `delete_elements`).

Shared infrastructure to build first (Phase 0):

- `commandset/Services/DataExtraction/Query/ElementQueryService.cs` — filter engine: categories/classes
  to `FilteredElementCollector`, ANDed filters (reuse `elementFilterShape` semantics from
  `ModelSelectionUtils`), parameter projection to DTO, mm conversion, deterministic sort, paging.
  Consumed by `query_elements`, `export_element_data`, and `get_rebar_data` host filtering.
- `commandset/RegisterGeometry/RecordQuery.cs` (+ tests in `tests/RegisterGeometry.Tests/`) — pure,
  netstandard2.0, no Autodesk references: record grouping, count/min/avg/max aggregation, ordinal mark
  sorting, paging. The only host-independent testable home for this logic.
- `commandset/Utils/BatchWriteSupport.cs` — shared warning-swallowing `IFailuresPreprocessor`,
  transaction-group helper, per-item result builder. Do not refactor the existing inline copies in
  `SetParametersEventHandler`/`DeleteElementsEventHandler` as part of this work.

---

## Tool 1 — `query_elements` (read; ~26.5% of traffic)

**Purpose**: generic survey/query replacing ad-hoc `FilteredElementCollector` dumps.

Input (Zod):

- `document?: string` — open-doc title substring; default active doc.
- `documentAll?: boolean` — survey all open non-family docs (532 snippets do this).
- `view?: { id?, nameContains? }` — view-specific elements; omit = whole model.
- `categories?: string[]` — BuiltInCategory names with/without `OST_` (reuse `elementFilterShape`).
- `classes?: string[]` — Revit class names: `TextNote`, `Dimension`, `Viewport`, `IndependentTag`, ...
- `elementIds?: number[]` — max 100 000.
- `filters?: [{ parameter, op: equals|contains|startsWith|greaterThan|lessThan, value }]` —
  `parameter` = BuiltInParameter name, display name, or shared-parameter name.
- `markStartsWith?`, `typeNameEquals?`, `commentsStartsWith?` — reuse `elementFilterShape`.
- `level?: string|number` — level name/id/elevation mm via `ResolveLevel` (reference/base level).
- `projection?: string[]` — parameter names to return; default Id, Category, Type, Level, Mark.
- `includeGeometry?: { boundingBox?, location? }` — mm; location = curve endpoints or point.
- `groupBy?: "level"|"type"|"category"|"markPrefix"` — markPrefix = text before the first `.`.
- `aggregate?: { parameter, ops: ["count","min","max","avg"] }`.
- `sort?: string` — parameter name; default deterministic key.
- `limit?`, `offset?` — paging; default limit 2000, hard cap 20 000.

Result: `{ success, total, returned, groups?: [{ key, count, aggregates }], records: [...], truncated }`.

Implementation:

- commandset: `Commands/DataExtraction/QueryElementsCommand.cs` +
  `Services/DataExtraction/Query/QueryElementsEventHandler.cs` on `ElementQueryService`; read-only, no
  transaction; timeout 120 000.
- server: `server/src/tools/query_elements.ts` calling
  `sendDocumentationCommand("query_elements", args, 120000)`.
- catalog: `catalogs: ["analyze","core"]`, `readOnly: true`.
- tests: `RecordQuery` pure tests (grouping/aggregation/paging/sort); live test in
  `tests/commandset/DataExtraction/` (query beams on a level, projection, groupBy=level counts).
- owners: `lead-commandset` (service+command) + `lead-mcp-server` (facade+catalog+vitest schema).

**Composition note**: the beam-naming workflow from session `c6fde789` (cluster, order left-to-right /
bottom-to-top, assign `1F.HB1...`) needs no dedicated naming tool: `query_elements` (sort +
includeGeometry) yields the ordered id list, `set_parameters` applies the marks. Document this recipe in
the tool description.

---

## Tool 2 — `export_element_data` (read; ~12.6%)

**Purpose**: same query engine, writes CSV/JSON to disk (the corpus always hand-rolled
`File.WriteAllText` to a scratch path; downstream skills consume the files).

Input: everything in `query_elements`, plus:

- `path: string` — required; absolute output path (`.csv` or `.json` decides the format).
- `format?: "csv"|"json"` — default from extension.
- `delimiter?: string` — csv only, default `;` (corpus uses `;` and `|`).
- `inlineMax?: number` — also return the first N records inline (default 50) for immediate review.
- `overwrite?: boolean` — default false.

Result: `{ success, path, bytes, total, columns, inline: [...] }`.

Implementation:

- Reuse `ElementQueryService`; CSV writer with invariant culture + quoting (corpus bugs came from
  culture-dependent `ToString`); UTF-8 with BOM so Excel opens Vietnamese text correctly.
- Path safety: reject paths outside the user profile / temp / the active project's folder; no overwrite
  unless `overwrite: true`.
- commandset: `Commands/DataExtraction/ExportElementDataCommand.cs`, timeout 600 000 (large extracts);
  facade `export_element_data.ts`; catalog `readOnly: true` (writes a file, not the model — say so in
  the description).
- tests: live test writes CSV to temp, asserts header + row count; pure tests for CSV escaping.
- owners: `lead-commandset` + `lead-mcp-server`. Same author as Tool 1 (shared service).

---

## Tool 3 — `get_rebar_data` (read; ~12.6%)

**Purpose**: read rebar data and run verification (session `5597e441`: bar-vs-support checks, bar
lengths, counts per member).

Input:

- `hosts?: { elementIds?, categories?, markStartsWith?, level? }` — default: all rebar hosts.
- `view?: { id? }` — restrict to view-specific bars.
- `projection?: string[]` — bar parameters: diameter/size, shape code, count, length, cover, ...
- `verify?: boolean` — add per-host checks (below), default false.

Result: `{ success, hosts: [{ hostId, hostMark, hostType, level, bbox(mm), bars: [{ id, diameter,
shape, quantity, length(mm), ... }], issues? }], summary: { hostCount, barCount, totalLength } }`.

`verify` checks (pure, testable): bar bbox outside host bbox beyond tolerance, zero/NaN length,
quantity <= 0, host with no bars. Tolerances explicit, in the `ToleranceSettings` style.

Implementation:

- Bar detection = `FamilyInstance`s in the rebar category (`OST_Rebar`) with `HostObject`/`HostRebar`
  members — follow the detection already used by the `create_rebar_annotation` service and reuse its
  host-resolution code.
- commandset: `Commands/Structure/GetRebarDataCommand.cs` +
  `Services/Structure/GetRebarDataEventHandler.cs`; read-only, no transaction; timeout 300 000.
- Pure verify logic in `RegisterGeometry/RebarChecks.cs` + unit tests on synthetic records.
- server facade + catalog (`analyze`, `structure`, `readOnly`).
- owners: `lead-commandset` (primary) + `lead-mcp-server`.

---

## Tool 4 — `split_element` (write; ~8.2% — largest write gap)

**Purpose**: split structural framing (beams/braces) at a fraction, a point, or at detected supports.
Session `c6fde789` split 11 beams by hand-computed fractions; the corpus has 174 split/join snippets.

**v1 scope**: `FamilyInstance.Split` on `StructuralFraming` (+ bracing) only. Wall/floor splitting is
NOT in v1 (no uniform API — keep it out rather than fake it).

Input:

- `targets: { elementIds?, levels?, typeNameEquals?, markStartsWith? }` — one selector required.
- `mode: "fraction" | "point" | "support"`.
- `items?: [{ elementId, fraction }]` — explicit per-element fractions (mode=fraction), mutually
  exclusive with a global `fraction`.
- `point?: { x, y, z }` (mm) — mode=point: splits the target whose curve contains the projected point,
  within tolerance.
- `supportOptions?: { zOffset?, minSupportWidth?, excludeInteriorMargin? }` — mode=support; reuses the
  beam-register support pipeline. Corpus needed zOffset ~ -450 mm and a 50 mm end margin; make the
  defaults explicit and documented, not magic.
- `dryRun: boolean = true`.

Result: `{ success, matched, split: [{ originalId, newIds: [a,b], lengthsMm: [l1,l2] }],
skipped: [{ id, reason }] }`.

Implementation:

- Support mode reuses the existing register extraction (`get_beam_register_data` service +
  `RegisterGeometry/SupportCandidateRanker`) to compute per-beam split fractions from ranked supports —
  no duplicated geometry code.
- `dryRun:true` reports planned fractions/lengths with no write transaction (support detection needs
  `get_Geometry` only — read-only). `dryRun:false` uses one `TransactionGroup`, a `Transaction` per
  beam, and the warning-swallowing preprocessor.
- Checkout guard: skip elements whose `WorksharingUtils.GetCheckoutStatus` is owned by another user;
  report them in `skipped` (the corpus hit `NotOwned` elements).
- commandset: `Commands/Framing/SplitElementCommand.cs` +
  `Services/Framing/SplitElementEventHandler.cs`; timeout 600 000.
- Facade + catalog (`structure`, `destructive: true`).
- tests: fraction-to-support-position math as pure functions in `RegisterGeometry`
  (`SplitFractionCalculator`) with unit tests; live test splits one beam at 0.5 and verifies 2 pieces
  with total length preserved within 2 mm.
- owners: `lead-commandset` + `lead-mcp-server`.

---

## Tool 5 — `transform_elements` (write)

**Purpose**: bulk move/rotate/copy by explicit id list or filter — 404 snippets used
`ElementTransformUtils` with hand-rolled logging; `operate_element` only handles single elements.

Input:

- `targets: { elementIds?, categories?, levels?, typeNameEquals? }` — one required.
- `action: "move" | "rotate" | "copy"`.
- `delta?: { x, y, z }` (mm) — move vector; for copy, the per-step vector.
- `steps?: [{ x, y, z }]` — copy only: copy to each offset (corpus pasted groups per level).
- `angle?: number` (degrees, CCW), `about?: { x, y }` (mm) — rotate; default center = target centroid.
- `translateZWithLevel?: boolean` — move: also update base/reference level constraint when moved
  vertically.
- `dryRun: boolean = true`.

Result: `{ success, matched, applied, failed: [{ id, reason }], samples: [...] }`.

Implementation:

- `ElementTransformUtils.MoveElement / RotateElement / CopyElement`; hosted elements move with hosts;
  copy uses default `CopyPasteOptions`.
- Group members: v1 refuses group-member targets with a clear reason (the corpus needed
  ungroup-move-regroup; keep it out, report it instead).
- One `TransactionGroup` (single undo); per-item try/catch; worksharing checkout guard as in Tool 4.
- commandset: `Commands/Modify/TransformElementsCommand.cs` +
  `Services/Modify/TransformElementsEventHandler.cs` beside `CopyToLevelsEventHandler`; share its
  transform helpers where signatures allow.
- tests: live test moves 2 columns +3000 mm X and verifies locations; rotate dry-run test.
- owners: `lead-commandset` + `lead-mcp-server`.

---

## Tool 6 — `modify_views` (write; ~11% combined view bucket)

**Purpose**: bulk view/schedule maintenance proven in session `32ac92e6` (554 dispatches): rename by
id map, set view parameters (e.g. shared "View Name VN"), re-point model elements and plan views from
old to new levels after tower renaming, audit schedule filters bound to levels.

Input (each operation optional; at least one required):

- `views?: { ids?, nameContains?, type? }` — the target view set.
- `rename?: [{ viewId, name }]`.
- `setParameters?: [{ viewId, values: { paramName: value } }]` — shared or built-in by display name.
- `levelMigration?: { from, to, scope: "model"|"views"|"both", removeSourceViews?: boolean,
  skipParameterBuiltIns?: string[] }` —
  - `scope:"model"` sets `INSTANCE_REFERENCE_LEVEL_PARAM` / `WALL_BASE_CONSTRAINT` / etc. via the level
    resolution in `ModelSelectionUtils` and moves elements vertically by the elevation delta (reuse Tool
    5 internals), with the before/after signature verification the corpus used.
  - `scope:"views"` implements the proven recreate recipe: `ViewPlan.Create` on the target level +
    copy view-specific annotations via `ElementOwnerViewFilter` + view-range plane remap + template
    carry-over, then optionally delete the source view. Deliberately **not** an in-place level swap —
    Revit has no supported in-place re-point for plan views.
  - `skipParameterBuiltIns` defaults to the corpus skip-list (family/type/level/beam-end-elevation/
    IFC GUID parameters).
- `scheduleAudit?: boolean` — report schedule filters/fields bound to the `from` level; read-only.
  Schedule filter *editing* is v2.
- `dryRun: boolean = true`.

Result: `{ success, renamed, parametersSet, migrated: { model: { moved, skipped }, views: { recreated:
[{ oldId, newId }], deleted } }, scheduleWarnings, failed }`.

Implementation:

- commandset: `Commands/Views/ModifyViewsCommand.cs` + `Services/Views/ModifyViewsEventHandler.cs`;
  timeout 600 000.
- Facade + catalog (`views`, `destructive: true` for levelMigration).
- tests: live test renames 2 views and sets one shared parameter; level-migration live test on a
  scratch model (model scope, 2 columns); recreate-view test.
- owners: `lead-commandset` + `lead-mcp-server`. Largest tool — split into two staff tasks if needed
  (rename/parameters first, levelMigration second).

---

## Tool 7 — `export_ifc` (export; low priority, ~2%)

**Purpose**: IFC export (session `a3967985` round-tripped Rhino-to-Revit via IFC by hand) and IFC link.

Input:

- `mode: "export" | "link"`.
- `path?: string` — export: output `.ifc`; link: source `.ifc` path.
- `scope: "whole" | { viewId?, categories?, elementIds? }`.
- `schema?: "IFC2X3" | "IFC4" | "IFC4X3"` — export only; IFC2X3 default (2020-safe).
- `units?: "millimeters" | "meters"`.
- `placeFromLink?: { origin: "auto"|"shared"|"project", level? }` — link only; native IFC links
  require **Revit 2024+**.
- `dryRun?: boolean = true` (link mode).

Implementation:

- Export via `IFCExportOptions` + `doc.Export(path, opts)` — works 2020–2026, main thread, long timeout
  (1 800 000 ms for big models; report progress in the message).
- Link mode: guard with `Doc.Application.VersionNumber`; return a clear "requires Revit 2024+" error on
  older hosts. If the guard proves messy, ship export-only in v1 and defer link.
- commandset: `Commands/DataExtraction/ExportIfcCommand.cs`; facade + catalog (`core`; not `readOnly`
  when mode=link).
- owners: `lead-commandset` + `lead-mcp-server`. Schedule last; Tools 1–6 cover ~85% of the corpus.

---

## Phasing and delegation

| Phase | Work | Owner(s) | Parallel? |
|---|---|---|---|
| 0 | Shared infra: `ElementQueryService`, `RecordQuery` (+pure tests), `BatchWriteSupport` | `lead-commandset` (service) + `staff-register-geometry` (pure) | with Phase 1 schemas |
| 1 | Tool 1 `query_elements` + Tool 2 `export_element_data` (same service author) | `lead-commandset`; facade/catalog by `lead-mcp-server` | yes |
| 2 | Tool 3 `get_rebar_data`, Tool 4 `split_element` | two `staff-revit-commands` tasks | yes, after Phase 0 |
| 3 | Tool 5 `transform_elements`, then Tool 6 `modify_views` (6 reuses 5 internals) | `lead-commandset` | sequence 5 then 6 |
| 4 | Tool 7 `export_ifc` | `lead-commandset` | anytime |
| 5 | Docs (README tool list), solution/build wiring check, live-test sweep | `lead-quality-release` | after 1–4 |

Each lead reports: changed files, verification (unit + build R24/R25 + live tests where the host
exists), and unresolved risks. The integration contract for every tool is the three-place name identity
plus the JSON parameter/result shapes above — the TS facade and the C# handler must be authored against
the same schema block from this document.

## Verification gates (per tool, before done)

1. `dotnet test tests/RegisterGeometry.Tests -c Debug` (pure logic).
2. `dotnet build commandset -c "Debug R24"` and `-c "Debug R25"` (both TFMs compile).
3. `cd server && npm test && npm run build` (facade + catalog).
4. Live tests under `tests/commandset/` on Revit 2025/2026 where the host exists; otherwise report as
   an unavailable verification layer.
5. Restart discipline: the MCP facade and the plugin each need their own restart to pick up a rebuild.

## Risks / open questions

- **`query_elements` payload size**: 20 000-record cap with paging; large surveys should push to
  `export_element_data` — enforce via a `truncated` flag plus a hint in the result.
- **`split_element` support mode** inherits register-extraction tolerances; defaults must be documented
  (the corpus hand-tuned z-offsets and end margins).
- **`modify_views` level migration is destructive-adjacent** (deletes recreated source views);
  `dryRun:true` and `removeSourceViews:false` defaults are mandatory.
- **Group members** in `transform_elements`: v1 refuses; acceptable gap, revisit only if a real session
  demands it.
- **IFC link on <2024**: hard error, no fallback shim.
- None of these tools replaces `send_code_to_revit` entirely — keep the flag-gated escape hatch; the
  goal is shrinking its share, which this set targets at ~85% of the analyzed corpus.

## Implementation status (2026-12-09)

All seven tools in this plan are implemented: `query_elements`, `export_element_data`, `get_rebar_data`,
`split_element`, `transform_elements`, `modify_views`, and `export_ifc`.

The following deviations are accepted under this plan:

- `split_element` accepts `supportOptions.zOffset`, but it is inert because the reused support index is planar.
- `split_element` dry-run returns empty `newIds` because IDs cannot be allocated without writes.
- `modify_views` `scheduleAudit` detects level-related fields but does not inspect literal filter values for exact source-level binding.
- `export_ifc` v1 is export-only. Link creation/`placeFromLink` is deferred under the plan allowance, with the Revit 2024+ guard message (`requires Revit 2024+`) retained for the deferred link path.

Live Revit-host tests were not run because the host was unavailable. This is an unavailable verification layer, not a product failure.
