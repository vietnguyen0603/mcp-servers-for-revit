# mcp-server-for-revit

MCP server for interacting with Autodesk Revit through AI assistants like Claude.

This package is the MCP server component of [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit). It exposes Revit operations as MCP tools that AI clients can call. The server communicates with the [Revit plugin](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit) over WebSocket to execute commands inside Revit.

> [!NOTE]
> This server requires the mcp-servers-for-revit Revit plugin to be installed and running inside Revit. See the [full project README](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit) for setup instructions.

## Setup

**Claude Code**

```bash
claude mcp add mcp-server-for-revit -- npx -y mcp-server-for-revit
```

**Claude Desktop**

Claude Desktop → Settings → Developer → Edit Config → `claude_desktop_config.json`:

```json
{
    "mcpServers": {
        "mcp-server-for-revit": {
            "command": "npx",
            "args": ["-y", "mcp-server-for-revit"]
        }
    }
}
```

Restart Claude Desktop. When you see the hammer icon, the MCP server is connected.

## Tool Catalogs

To keep the MCP client's context window small, the server can expose tools in two layers (the default `REVIT_MCP_TOOL_MODE=all` loads every tool up front instead):

- **Layer 1 (always loaded):** the `core` catalog plus three meta tools, about 3k tokens in total.
  - `search_tools` finds tools by keyword or catalog.
  - `enable_catalog` loads a catalog's tools as native tools.
  - `call_tool` runs a **read-only** catalog tool without loading it.
- **Layer 2 (on demand):** catalogs modelled on the Revit ribbon tabs:

| Catalog | Aliases | Contents |
| ------- | ------- | -------- |
| `architecture` | `arch` | Walls, doors, windows, floors, roofs, rooms, levels, grids |
| `structure` | `struct`, `register` | Framing systems, register extraction (grid, column/wall, beam), shared modelling tools |
| `annotate` | `drafting` | Dimensions, tags, text, detail lines, regions, components, clouds, spot elevations, rebar annotation |
| `views` | `sheets`, `schedule` | Views, sheets, viewports, schedules, templates, filters, overrides, revisions, export |
| `modify` | `edit` | Select, hide, recolor, transparency, delete |
| `analyze` | `analysis` | Model statistics, material quantities, room data export |
| `data` | `database` | Local SQLite project and room storage |
| `automation` | `code` | Run C# code inside Revit |

In `dynamic` mode, tools that modify the model can only be called after their catalog is enabled, so the client's per-tool permission prompts still apply.

Configure the behaviour with environment variables on the MCP server:

| Variable | Values | Default |
| -------- | ------ | ------- |
| `REVIT_MCP_TOOL_MODE` | `all` (expose every tool up front) or `dynamic` (layered) | `all` |
| `REVIT_MCP_CATALOGS` | Comma-separated catalogs to load at startup, e.g. `structure,drafting` | *(none)* |
| `REVIT_MCP_ALLOW_RAW_CODE` | `1` lets `send_code_to_revit` run raw C# | *(unset)* |

By default every tool is exposed up front. Set `REVIT_MCP_TOOL_MODE=dynamic` for the layered mode, which relies on the client refreshing its tool list when it receives `notifications/tools/list_changed`. If your client does not, read-only tools still work through `call_tool`, and you can preload write-tool catalogs with `REVIT_MCP_CATALOGS`.

## Supported Tools

## Units

Geometry and quantity inputs and outputs in model space use the active wire unit, resolved per dispatch from the connected Revit project with the read-only `get_wire_units` command, which returns `{ wireUnit, imperial, lengthUnitTypeId, documentId }`. Metric projects use millimetres — byte-identical to the original contract — and command handlers convert these values to and from Revit internal feet; clients must not send internal feet. Feet-family imperial projects (Decimal Feet, Architectural, Engineering length units) use Revit internal decimal feet directly (`wireUnit: "ft"`, no mm round-trip conversion): model-space outputs omit the `Mm` suffix and return `"units": "ft"`, tagged unit-string inputs are resolved at dispatch time, and plain numbers pass through unchanged. Paper- and sheet-space values stay millimetres in every mode. Command sets older than this contract always report millimetres, so the server falls back to mm when `get_wire_units` is unavailable. Tools that intentionally use a Revit display format identify that exception in their own schema.

| Tool | Catalog | Description |
| ---- | ------- | ----------- |
| `get_current_view_info` | core | Get current active view info |
| `get_current_view_elements` | core | Get elements from the current active view |
| `get_available_family_types` | core | Get available family types in current project |
| `get_selected_elements` | core | Get currently selected elements |
| `get_material_quantities` | analyze | Calculate material quantities and takeoffs |
| `ai_element_filter` | core | Intelligent element querying tool for AI assistants |
| `analyze_model_statistics` | analyze | Analyze model complexity with element counts |
| `create_point_based_element` | architecture, structure | Create point-based elements (door, window, furniture) |
| `create_line_based_element` | architecture, structure | Create line-based elements (wall, beam, pipe) |
| `create_surface_based_element` | architecture, structure | Create surface-based elements (floor, ceiling, roof) |
| `create_slabs` | structure, architecture | Create floors and foundation slabs with openings, step offsets, arcs and slope arrows (bulk, CSV/JSON files) |
| `create_foundations` | structure | Create isolated footings, piles (under caps by mark), polygonal pile caps and line-based grade beams (copies of a hand-placed seed) in bulk (CSV/JSON files) |
| `create_grid` | architecture, structure | Create a grid system with smart spacing generation |
| `create_level` | architecture, structure | Create levels at specified elevations |
| `create_offset_levels` | structure, architecture | Create levels offset from source levels (e.g. TOP PLATE 1' below each floor) with matching extents |
| `set_wall_top_levels` | modify, structure, architecture | Re-constrain wall tops to another level (e.g. interior walls to TOP PLATE), with dry run |
| `manage_wall_types` | architecture, structure | List, duplicate, modify or create wall types (width/depth in mm) |
| `create_room` | architecture | Create and place rooms at specified locations |
| `create_dimensions` | annotate | Create dimension annotations in the current view |
| `create_structural_framing_system` | structure | Create a structural beam framing system |
| `create_structural_columns` | structure | Place structural columns between levels in bulk (inline or CSV/JSON data file) |
| `create_beams` | structure | Place structural beams on levels in bulk with offsets, justification and join control |
| `create_trusses` | structure | Place structural trusses along plan lines in bulk, with parallel arrays, bearing chord, height and chord/web types |
| `create_member_array` | structure | Lay out purlins/girts between two bounding lines (spacing along the slope, boundary trim, slope rotation) as framing |
| `create_family` | structure, architecture | Build a parametric family (.rfa) from a template, load it and create sized types: foundations (barrette / bored pile) or columns and framing with standard or built-up steel sections (I, box girder with flange overhang, cruciform, rect, circle, pipe, polygon); flex-tested before saving |
| `modify_structural_members` | structure, modify | Edit placed beams/columns by filter: swap type, structural usage, offsets, levels, justification, mark/comments |
| `set_floor_offset` | structure | Set the height-above-level offset (mm) of selected floors and return the resulting bounding boxes |
| `attach_columns` | structure, modify | Attach/detach column tops and bases to beams, floors, roofs (auto-found above/below or by id), with justification, cut style and offset |
| `modify_foundation_piers` | structure, modify | Change the type and/or length (mm) of foundation piers matched by family, type, mark or level (dry run supported) |
| `summarize_structural_members` | structure | Group placed beams/columns by comments, mark, type, usage or level with counts and elevation ranges |
| `delete_element` | modify | Delete elements by ID |
| `rename_families_types` | modify, annotate | Find/replace family, type and system type names (e.g. TT -> AC template clean-up), dry run with collisions and names that can't be renamed in place |
| `merge_duplicate_families` | modify, annotate | Merge duplicate families/types whose parameters and drawn geometry match: switch instances, re-point references, delete duplicates (skips grouped instances) |
| `operate_element` | modify | Operate on elements (select, setColor, hide, etc.) |
| `color_elements` | modify | Color elements based on a parameter value |
| `tag_all_walls` | annotate | Tag all walls in the current view |
| `tag_all_rooms` | annotate | Tag all rooms in the current view |
| `tag_elements` | annotate | Tag elements of any category in a view (by id or category, skipping already-tagged) |
| `create_text_note` | annotate | Create text notes in a view or on a sheet (optional fit-to-text width and measured extents) |
| `measure_text_notes` | annotate | Measure text note extents (paper and model mm), line count and wrapping |
| `list_drafting_types` | annotate, views | List text, dimension, filled region, line style, viewport and title block types |
| `get_drafting_standards` | annotate, views | Harvest the styles, types, detail families by role, viewport types, scales and view naming used in drafting views (markdown snapshot or JSON) |
| `audit_detail_library` | annotate, views | QA the typical-detail library: stale bubbles, unplaced views, naming, non-standard types, CAD leftovers, text overlaps, numeric dim overrides, drawing list |
| `search_detail_library` | views, annotate, data | Keyword search of drafting views (name, sheet/detail number, note text, family names) via a per-document SQLite index |
| `create_detail_lines` | annotate | Create detail lines and arcs with a line style |
| `create_filled_region` | annotate | Create filled or masking regions from boundary loops |
| `place_detail_component` | annotate | Place point- or line-based detail components, or copy an existing one to new points |
| `place_annotation_symbol` | annotate | Place generic annotation symbols (sub-detail titles, weld symbols) with parameters and leaders |
| `create_revision_cloud` | annotate | Create revision clouds around rectangles or polygons |
| `create_grid_dimensions` | annotate, structure | Create grid chain and overall dimensions in a view |
| `create_spot_elevations` | annotate, structure | Create spot elevations and spot coordinates on elements |
| `get_dimension_details` | annotate, views | Read dimensions in a view or by id with values (mm and feet-inches) and their referenced elements |
| `find_tag_overlaps` | annotate | Report annotation overlaps plus crossed, loose and overlong native or leader-style detail-line leaders (read-only) |
| `delete_orphaned_tags` | annotate | Delete tags that no longer reference an element |
| `create_rebar_annotation` | annotate, structure | Create multi-rebar annotations and rebar tags |
| `list_views` | views | List views, templates and view family types with their sheet placements |
| `get_view_details` | views | Read detailed properties of views (type, scale, level, template, crop box and model bbox in mm) |
| `list_sheets` | views | List sheets with title blocks, viewports and schedules, plus title block types |
| `create_view` | views | Create plans, sections, elevations, 3D and drafting views |
| `duplicate_view` | views | Duplicate views (copy, with detailing, or dependent) |
| `create_sheet` | views | Create sheets with title block, number, name, parameters and revisions |
| `place_viewport` | views | Place views and schedules on sheets |
| `create_schedule` | views, analyze | Create schedules with fields, filters and sorting/grouping |
| `get_schedule_data` | views, analyze | Read schedule rows, or list schedules |
| `apply_view_template` | views | Apply or remove view templates on views |
| `create_view_filter` | views | Create parameter filters and add them to views with overrides |
| `override_graphics` | views, modify | Override graphics of elements or categories in a view |
| `export_sheets` | views | Export sheets or views to PDF or DWG |
| `export_view_image` | views | Export views to image files |
| `list_revisions` | views | List revisions and the sheets they appear on |
| `create_revision` | views | Create revisions |
| `update_sheets` | views | Rename, renumber and set parameters or revisions on sheets |
| `create_callout` | views | Create callout views |
| `set_crop_region` | views | Set or fit the crop region of views |
| `set_view_range` | views | Set the view range of plan views |
| `manage_scope_boxes` | views | List scope boxes with their mm bounding boxes; resize or delete them |
| `align_viewports` | views | Align viewports across sheets |
| `update_viewports` | views | Renumber, retype, move, anchor and adjust titles of placed viewports |
| `layout_detail_sheet_grid` | views | Re-lay out a typical-detail sheet series on the office 12-cell grid: measure, plan, apply (new sheets, detail numbers, reference remap; dry run by default) and verify |
| `cleanup_drafting_views` | views | Find and delete drafting views by id or name substring (dry run supported) |
| `export_room_data` | analyze, architecture | Export all room data from the project |
| `get_grid_register_data` | structure | Return register-ready grid data (one record per grid, axis family and coordinate in mm) |
| `get_column_wall_register_data` | structure | Return register-ready column and wall data (one record per physical column or wall leg in mm) |
| `get_beam_register_data` | structure | Return register-ready beam data with start/end supports and face-to-face clear span (mm) |
| `link_cad` | structure, architecture, annotate | Link or import a DWG/DXF (view or all views, units, origin/center/shared, level, colour, layers, pin); returns instance/type ids, transform and layers |
| `get_cad_geometry` | structure, annotate | Read a CAD import's lines/arcs/circles/polylines in model mm grouped by layer (filters, summary mode); lists imports without an id. Texts are not exposed by the API |
| `trace_cad_import` | annotate, modify | Redraw a CAD import as detail or model lines with a layer to line style map, optionally delete the import (dry run by default) |
| `purge_cad_leftovers` | annotate, modify | Delete unused CAD types and imported `*.dwg-N` filled region types (fill patterns opt-in), optional remap of regions (dry run by default) |
| `store_project_data` | data | Store project metadata in local database |
| `store_room_data` | data | Store room metadata in local database |
| `query_stored_data` | data | Query stored project and room data |
| `send_code_to_revit` | automation | Send C# code to Revit to execute (refuses unless `REVIT_MCP_ALLOW_RAW_CODE=1`) |
| `say_hello` | core | Display a greeting dialog in Revit (connection test) |
| `list_revit_sessions` | core | List Revit sessions running on this PC |
| `select_revit_session` | core | Choose the Revit session for this chat |

## Several Revits on one PC

Each Revit takes the first free port from 8080 to 8089. With one Revit, everything works as before. With two or more, choose once in a form, or from a numbered list in chat when the AI app shows no form. The AI then passes `revitSession` on every call. Nothing runs on a guess, and a closed Revit is never replaced by another while a call carries its id.

Setting `REVIT_PORT` or `REVIT_HOST` turns the picker off. Both the plugin and server must be version 1.7.0. A session is `ready` when no MCP command is running; it can still have a dialog open.

## Updating over the LAN feed

The compiled server executable ships through an office LAN update feed, modelled on the opencode desktop feed. The Revit plugin is **not** covered by this feed; it still updates manually via the AddIn zip.

### Build and publish

```bash
# build the self-contained exe -> dist/revit-mcp.exe (requires bun)
npm run build:exe

# print the publish plan without writing or uploading anything
npm run publish:update -- --dry-run

# generate and verify dist/latest.yml only
npm run publish:update -- --no-publish

# publish to the feed (requires ssh access to erp-server)
npm run publish:update
```

The version comes from `server/package.json` - bump it before publishing, because the feed refuses equal or older versions. Publishing uploads `dist/revit-mcp.exe` as the versioned asset (dot-temp name, then `mv` into place), flips `latest.yml` into place atomically last, and prunes the server to the newest 3 release exes.

### Feed contract

| Item | Value |
| ---- | ----- |
| Feed URL | `http://172.16.20.5/opencode-updates/mcp-revit/win/` |
| Server dir | `erp-server:~/opencode-updates/mcp-revit/win` (nginx, same pattern as the desktop feed) |
| Manifest | `latest.yml`: `version: "<semver>"` and `files: [{ url: "revit-mcp-win-x64-<version>.exe", sha512: "<base64 sha512>" }]` |
| Asset | `server/dist/revit-mcp.exe` published renamed to `revit-mcp-win-x64-<version>.exe` |
| Version source | `server/package.json` |
| Blockmap | none (plain exe, not electron-updater) |
| Retention | newest 3 release exes kept on the server |

### Pointing opencode at the installed exe

The updater keeps the current exe at `%LOCALAPPDATA%\revit-mcp\revit-mcp.exe`. Configure the MCP entry with opencode's local server shape (`type: "local"` and a `command` array are both required):

```json
{
    "mcp": {
        "mcp-server-for-revit": {
            "type": "local",
            "command": ["%LOCALAPPDATA%\\revit-mcp\\revit-mcp.exe"],
            "enabled": true
        }
    }
}
```

If your opencode build does not expand `%LOCALAPPDATA%`, put the absolute path in `command` instead (e.g. `C:\\Users\\<you>\\AppData\\Local\\revit-mcp\\revit-mcp.exe`).

**Advanced:** `REVIT_MCP_UPDATE_SERVER` and `REVIT_MCP_UPDATER` are internal/dev overrides. Normal users never set them - the production feed URL is baked into the exe, and a production opencode config contains no `environment` block.

## Development

```bash
npm install
npm run build
```

## License

[MIT](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit/blob/main/LICENSE)
