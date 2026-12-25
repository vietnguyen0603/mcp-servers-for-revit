/**
 * Catalog placement and safety metadata for every tool in `src/tools/`.
 *
 * - `catalogs`: first entry is the primary catalog; a tool may appear in
 *   several catalogs and is enabled when any of them is enabled.
 * - `readOnly`: the tool does not change the Revit model or local database.
 *   Only read-only tools may be invoked through the `call_tool` proxy.
 * - `destructive`: the tool may delete or irreversibly change model content.
 * - `keywords`: extra search terms that do not appear in the description.
 *
 * Every tool registered from `src/tools/` must have an entry here; the tool
 * catalog test enforces this.
 */
export interface ToolManifestEntry {
  catalogs: string[];
  readOnly: boolean;
  destructive?: boolean;
  keywords?: string[];
}

export const TOOL_MANIFEST: Record<string, ToolManifestEntry> = {
  // core (layer 1)
  say_hello: { catalogs: ["core"], readOnly: true, keywords: ["ping", "connection", "test"] },
  get_current_view_info: { catalogs: ["core"], readOnly: true, keywords: ["active view", "scale"] },
  get_current_view_elements: { catalogs: ["core"], readOnly: true },
  get_selected_elements: { catalogs: ["core"], readOnly: true, keywords: ["selection"] },
  get_available_family_types: { catalogs: ["core"], readOnly: true, keywords: ["family", "type", "symbol"] },
  ai_element_filter: { catalogs: ["core"], readOnly: true, keywords: ["find", "filter", "search", "elements"] },
  capture_view: {
    catalogs: ["core", "views"],
    readOnly: true,
    keywords: ["screenshot", "image", "zoom to fit", "refresh", "preview", "check result"],
  },
  get_document_info: {
    catalogs: ["core"],
    readOnly: true,
    keywords: ["document", "project", "file", "title", "path", "units", "levels", "workshared", "saved", "open documents"],
  },
  get_revit_session: {
    catalogs: ["core"],
    readOnly: true,
    keywords: ["session", "connected Revit", "machine", "user", "process", "pid", "active document", "open documents", "ui state", "modal dialog"],
  },
  list_revit_sessions: {
    catalogs: ["core"],
    readOnly: true,
    keywords: [
      "session",
      "revit sessions",
      "discovery",
      "multiple revit",
      "picker",
      "choose revit",
      "port",
      "pid",
      "busy",
      "ready",
      "older plugin",
    ],
  },
  select_revit_session: {
    catalogs: ["core"],
    readOnly: true,
    keywords: [
      "session",
      "select revit",
      "choose revit",
      "picker",
      "elicitation",
      "switch revit",
      "multiple revit",
      "revitSession",
    ],
  },
  get_server_version: {
    catalogs: ["core"],
    readOnly: true,
    keywords: ["version", "update", "upgrade", "updater", "self-update", "staged", "feed"],
  },

  // architecture / structure modelling
  create_point_based_element: {
    catalogs: ["architecture", "structure"],
    readOnly: false,
    keywords: ["door", "window", "furniture", "column", "place", "family instance"],
  },
  create_line_based_element: {
    catalogs: ["architecture", "structure"],
    readOnly: false,
    keywords: ["wall", "beam", "pipe", "duct"],
  },
  create_surface_based_element: {
    catalogs: ["architecture", "structure"],
    readOnly: false,
    keywords: ["floor", "slab", "ceiling", "roof"],
  },
  create_family_type: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["type", "duplicate", "section", "size", "family type", "steel section", "thickness", "footing size"],
  },
  load_family: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["load", "family", "rfa", "library", "pile cap", "column family", "beam family"],
  },
  copy_families: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["copy", "transfer", "family", "families", "type", "reference model", "template", "library", "rfa", "system type", "floor type"],
  },
  rename_families_types: {
    catalogs: ["modify", "annotate"],
    readOnly: false,
    keywords: ["rename", "find replace", "prefix", "template clean-up", "TT", "AC", "family name", "type name", "system type", "text type", "dimension type", "viewport type", "regex", "office standards"],
  },
  merge_duplicate_families: {
    catalogs: ["modify", "annotate"],
    readOnly: false,
    destructive: true,
    keywords: ["duplicate", "merge", "purge", "replace type", "swap type", "template clean-up", "dedupe", "identical families", "consolidate", "family types"],
  },
  create_slabs: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["floor", "slab", "opening", "shaft", "step", "drop", "foundation slab", "raft", "basement slab", "bulk", "csv", "zone", "band", "drop panel", "thickening", "recess", "pt slab"],
  },
  create_foundations: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["footing", "pile", "pile cap", "isolated footing", "foundation", "bulk", "csv", "hexagonal cap", "grade beam", "strip footing", "wall footing", "continuous footing", "line-based"],
  },
  pdf_extract: {
    catalogs: ["structure", "views"],
    readOnly: true,
    keywords: ["pdf", "drawing", "vector", "calibrate", "scale", "grid bubble", "columns", "walls", "beams", "slab outline", "openings", "piles", "barrette", "takeoff", "coordinates", "model from pdf"],
  },
  manage_view_templates: {
    catalogs: ["views"],
    readOnly: false,
    keywords: ["view template", "template", "visibility graphics", "v/g", "drawing style", "category overrides", "hidden lines", "controlled parameters", "detail level", "discipline"],
  },
  manage_annotation_types: {
    catalogs: ["annotate", "views"],
    readOnly: false,
    keywords: ["text type", "dimension type", "spot elevation type", "grid type", "level type", "viewport type", "arrowhead", "tick mark", "text size", "font", "units", "drawing style", "standards", "default type"],
  },
  set_grid_display: {
    catalogs: ["views", "annotate"],
    readOnly: false,
    keywords: ["grid bubble", "bubble end", "grid head", "2d extents", "crop", "datum", "propagate extents", "grid visibility"],
  },
  copy_project_standards: {
    catalogs: ["views", "annotate"],
    readOnly: false,
    destructive: true,
    keywords: ["transfer project standards", "office standards", "template", "view template", "filter", "text type", "dimension type", "line style", "line pattern", "fill pattern", "object styles", "arrowhead", "tag family", "title block", "drawing style"],
  },
  export_project_style: {
    catalogs: ["views", "annotate"],
    readOnly: true,
    keywords: ["drawing style", "office standards", "style profile", "json", "view template", "filter", "text type", "dimension type", "line style", "object styles", "harvest", "capture"],
  },
  create_project_parameter: {
    catalogs: ["modify", "structure"],
    readOnly: false,
    keywords: ["shared parameter", "project parameter", "binding", "bind", "category", "instance", "type", "tag text", "label", "list parameters"],
  },
  set_parameters: {
    catalogs: ["modify", "structure"],
    readOnly: false,
    keywords: ["parameter", "bulk", "mark", "comments", "expression", "template", "compose", "tag text", "label", "type parameter", "csv"],
  },
  set_wall_top_levels: {
    catalogs: ["modify", "structure", "architecture"],
    readOnly: false,
    keywords: ["wall", "top constraint", "top plate", "below floor", "interior wall", "level", "retarget", "height"],
  },
  probe_tag_types: {
    catalogs: ["annotate"],
    readOnly: true,
    keywords: ["tag", "tag family", "label", "which parameter", "tag text", "mark", "type mark", "tag type"],
  },
  manage_graphics_standards: {
    catalogs: ["annotate", "views"],
    readOnly: false,
    keywords: ["line pattern", "line style", "fill pattern", "hatch", "object styles", "line weight", "pen", "standards", "template", "dashed", "hidden"],
  },
  dimension_elements: {
    catalogs: ["annotate", "structure"],
    readOnly: false,
    keywords: ["dimension", "column dimension", "wall thickness", "shear wall", "core wall", "grid offset", "column layout", "setting out"],
  },
  snap_to_grid: {
    catalogs: ["structure", "modify"],
    readOnly: false,
    keywords: ["snap", "round", "align", "grid offset", "position error", "setting out", "clean model", "tolerance", "extracted model", "column position"],
  },
  style_tag_families: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["tag family", "label", "font", "text size", "width factor", "grid head", "level head", "view title", "match text style", "line weight", "reload family"],
  },
  create_family: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["family", "rfa", "parametric", "template", "pile", "barrette", "bored pile", "custom family", "build family", "missing family", "column", "beam", "framing", "cruciform", "box girder", "built-up", "welded", "I hộp", "steel section", "hollow section", "pipe"],
  },
  create_openings: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["opening", "shaft", "void", "core", "lift shaft", "riser", "wall opening", "floor opening", "penetration", "bulk", "csv"],
  },
  create_stairs: {
    catalogs: ["architecture", "structure"],
    readOnly: false,
    keywords: ["stair", "staircase", "flight", "landing", "u-shaped", "dog-leg", "riser", "tread", "core", "bulk"],
  },
  create_walls: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["wall", "core wall", "shear wall", "diaphragm wall", "retaining wall", "thickness", "bulk", "csv", "location line"],
  },
  manage_wall_types: {
    catalogs: ["architecture", "structure"],
    readOnly: false,
    keywords: ["wall", "wall type", "duplicate", "width", "depth", "thickness"],
  },
  set_floor_offset: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["floor", "slab", "height above level", "offset", "elevation"],
  },
  modify_foundation_piers: {
    catalogs: ["structure", "modify"],
    readOnly: false,
    keywords: ["foundation", "pier", "pile", "length", "type", "mark"],
  },
  save_document: { catalogs: ["core"], readOnly: false, keywords: ["save", "save as", "file", "rvt", "central", "compact"] },
  open_document: {
    catalogs: ["core"],
    readOnly: false,
    keywords: ["open", "new project", "template", "rvt", "detach", "central", "activate", "file"],
  },
  copy_to_levels: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["copy", "paste aligned", "selected levels", "typical floor", "repeat", "levels", "storey", "duplicate floor"],
  },
  set_workset: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["workset", "worksharing", "partition", "central", "list worksets"],
  },
  delete_elements: {
    catalogs: ["modify"],
    readOnly: false,
    destructive: true,
    keywords: ["remove", "bulk", "purge", "filter", "comments", "rerun", "clean"],
  },
  join_elements: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["join geometry", "switch join order", "cut", "unjoin", "concrete", "clean up", "overlap"],
  },
  check_model: {
    catalogs: ["analyze", "structure"],
    readOnly: true,
    keywords: ["qa", "qc", "audit", "clash", "overlap", "duplicate", "unsupported", "elevation", "count", "verify", "floating"],
  },
  create_level: { catalogs: ["architecture", "structure"], readOnly: false, keywords: ["datum", "elevation", "storey"] },
  create_grid: { catalogs: ["architecture", "structure"], readOnly: false, keywords: ["datum", "axis", "gridline"] },
  create_grids: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    destructive: true,
    keywords: ["datum", "axis", "gridline", "grid names", "irregular spacing", "arc grid", "replace"],
  },
  modify_levels: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["datum", "level", "rename", "elevation", "storey", "building story", "structural plan", "floor plan"],
  },
  create_offset_levels: {
    catalogs: ["structure", "architecture"],
    readOnly: false,
    keywords: ["datum", "level", "top plate", "offset", "below floor", "extents", "bubble", "elevation"],
  },
  create_room: { catalogs: ["architecture"], readOnly: false, keywords: ["space"] },
  create_structural_framing_system: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["beam system", "joist", "framing"],
  },
  create_structural_columns: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["column", "steel column", "place columns", "bulk", "csv", "storey", "level to level"],
  },
  create_beams: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["beam", "girder", "joist", "framing", "steel beam", "bulk", "csv", "justification"],
  },
  create_trusses: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["truss", "roof truss", "steel truss", "chord", "web", "howe", "pratt", "warren", "span", "array", "bulk"],
  },
  create_member_array: {
    catalogs: ["structure"],
    readOnly: false,
    keywords: ["purlin", "girt", "joist", "roof", "slope", "eave", "ridge", "spacing", "layout", "array", "framing", "beam"],
  },
  modify_structural_members: {
    catalogs: ["structure", "modify"],
    readOnly: false,
    keywords: ["beam", "column", "girder", "header", "post", "change type", "swap type", "structural usage", "offset", "top level", "justification", "framing"],
  },
  attach_columns: {
    catalogs: ["structure", "modify"],
    readOnly: false,
    keywords: ["column", "attach top", "attach base", "detach", "column attachment", "beam", "floor", "roof", "post"],
  },
  summarize_structural_members: {
    catalogs: ["structure"],
    readOnly: true,
    keywords: ["beam", "column", "girder", "count", "verify", "check", "quantities", "elevation", "framing", "schedule"],
  },
  get_grid_register_data: { catalogs: ["structure"], readOnly: true, keywords: ["register", "schedule", "axis"] },
  get_column_wall_register_data: {
    catalogs: ["structure"],
    readOnly: true,
    keywords: ["register", "schedule", "column", "wall", "pier"],
  },
  get_beam_register_data: {
    catalogs: ["structure"],
    readOnly: true,
    keywords: ["register", "schedule", "beam", "span", "support"],
  },

  // annotate / drafting
  create_dimensions: { catalogs: ["annotate"], readOnly: false, keywords: ["dimension", "drafting"] },
  tag_all_walls: { catalogs: ["annotate"], readOnly: false, keywords: ["tag", "wall", "drafting"] },
  tag_all_rooms: { catalogs: ["annotate"], readOnly: false, keywords: ["tag", "room", "drafting"] },
  tag_elements: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["tag", "label", "beam", "column", "door", "window", "untagged", "drafting"],
  },
  create_text_note: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["text", "note", "label", "drafting", "leader", "fit width", "extents", "rotated text", "imperial"],
  },
  measure_text_notes: {
    catalogs: ["annotate"],
    readOnly: true,
    keywords: ["text", "note", "extents", "size", "width", "height", "wrap", "bounding box", "drafting"],
  },
  get_view_annotations: {
    catalogs: ["annotate", "views"],
    readOnly: true,
    keywords: ["read", "list", "detail line", "text", "dimension", "filled region", "drafting", "2d"],
  },
  modify_annotations: {
    catalogs: ["annotate"],
    readOnly: false,
    destructive: true,
    keywords: ["edit", "move", "copy", "rotate", "delete", "text", "line style", "drafting", "2d", "leader", "dimension text", "override", "mirror", "flip", "set curve", "line-based", "arrow", "imperial"],
  },
  find_replace_text: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["find replace", "text note", "spell check", "word", "formatted text", "annotation", "dry run"],
  },
  create_detail_lines: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["detail line", "detail curve", "arc", "line style", "drafting"],
  },
  array_annotations: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["array", "repeat", "spacing", "o.c.", "on center", "pattern", "copy", "rebar dots", "nails", "screws", "drafting"],
  },
  list_detail_groups: {
    catalogs: ["annotate"],
    readOnly: true,
    keywords: ["detail group", "group type", "typical", "symbol", "library", "drafting"],
  },
  modify_detail_groups: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["detail group", "place group", "create group", "ungroup", "typical", "symbol", "drafting"],
  },
  create_filled_region: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["filled region", "hatch", "pattern", "masking region", "drafting"],
  },
  place_detail_component: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["detail component", "detail item", "repeating detail", "drafting"],
  },
  place_annotation_symbol: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: [
      "generic annotation",
      "symbol",
      "subtitle",
      "sub-detail title",
      "weld symbol",
      "elevation marker",
      "leader",
      "drafting",
    ],
  },
  draw_detail: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: [
      "typical detail",
      "build",
      "redraw",
      "image",
      "pixels",
      "inches",
      "tag",
      "batch",
      "drafting view",
      "detail line",
      "filled region",
      "dimension",
      "text",
      "drafting",
    ],
  },
  create_drafted_table: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["table", "schedule", "grid", "merged cells", "rebar schedule", "drafted schedule", "drafting"],
  },
  create_revision_cloud: { catalogs: ["annotate"], readOnly: false, keywords: ["revision", "cloud", "markup"] },
  create_grid_dimensions: {
    catalogs: ["annotate", "structure"],
    readOnly: false,
    keywords: ["dimension", "grid", "chain", "overall", "axis", "drafting"],
  },
  create_spot_elevations: {
    catalogs: ["annotate", "structure"],
    readOnly: false,
    keywords: ["spot elevation", "spot coordinate", "level", "top of beam", "drafting"],
  },
  find_tag_overlaps: {
    catalogs: ["annotate"],
    readOnly: true,
    keywords: ["tag", "overlap", "clash", "cleanup", "qa", "leader", "loose end", "dimension crossing"],
  },
  delete_orphaned_tags: {
    catalogs: ["annotate"],
    readOnly: false,
    destructive: true,
    keywords: ["tag", "orphan", "empty", "cleanup"],
  },
  create_rebar_annotation: {
    catalogs: ["annotate", "structure"],
    readOnly: false,
    keywords: ["rebar", "multi-rebar", "reinforcement", "tag", "dimension"],
  },
  list_drafting_types: {
    catalogs: ["annotate", "views"],
    readOnly: true,
    keywords: ["text type", "dimension type", "filled region type", "line style", "viewport type", "title block", "standards", "drafting"],
  },
  get_dimension_details: {
    catalogs: ["annotate", "views"],
    readOnly: true,
    keywords: ["dimension", "value", "reference", "feet inches", "mark"],
  },

  // views / sheets
  list_views: {
    catalogs: ["views"],
    readOnly: true,
    keywords: ["view template", "view family type", "plan", "section", "elevation", "placed"],
  },
  get_view_details: {
    catalogs: ["views"],
    readOnly: true,
    keywords: ["view", "crop box", "bounding box", "template", "scale", "level"],
  },
  manage_scope_boxes: {
    catalogs: ["views"],
    readOnly: false,
    destructive: true,
    keywords: ["scope box", "resize", "bounding box", "delete"],
  },
  cleanup_drafting_views: {
    catalogs: ["views"],
    readOnly: false,
    destructive: true,
    keywords: ["drafting view", "cleanup", "delete", "dry run"],
  },
  list_sheets: { catalogs: ["views"], readOnly: true, keywords: ["sheet", "titleblock", "title block", "viewport"] },
  create_view: {
    catalogs: ["views"],
    readOnly: false,
    keywords: ["plan", "floor plan", "structural plan", "ceiling", "section", "elevation", "3d", "drafting view"],
  },
  duplicate_view: { catalogs: ["views"], readOnly: false, keywords: ["copy", "dependent", "detailing"] },
  create_sheet: { catalogs: ["views"], readOnly: false, keywords: ["sheet", "titleblock", "title block", "revision"] },
  place_viewport: { catalogs: ["views"], readOnly: false, keywords: ["viewport", "sheet", "place view", "layout"] },
  update_viewports: {
    catalogs: ["views"],
    readOnly: false,
    keywords: ["viewport", "detail number", "renumber", "anchor", "align", "viewport type", "title", "label", "sheet"],
  },
  create_schedule: {
    catalogs: ["views", "analyze"],
    readOnly: false,
    keywords: ["schedule", "quantities", "table", "fields", "filter"],
  },
  get_schedule_data: {
    catalogs: ["views", "analyze"],
    readOnly: true,
    keywords: ["schedule", "table", "rows", "export"],
  },
  apply_view_template: { catalogs: ["views"], readOnly: false, keywords: ["view template", "template", "standards"] },
  create_view_filter: {
    catalogs: ["views"],
    readOnly: false,
    keywords: ["filter", "visibility", "graphics", "parameter filter", "rule"],
  },
  override_graphics: {
    catalogs: ["views", "modify"],
    readOnly: false,
    keywords: ["override", "visibility", "graphics", "halftone", "line weight", "pattern", "category"],
  },
  export_sheets: { catalogs: ["views"], readOnly: false, keywords: ["pdf", "dwg", "print", "publish", "export"] },
  export_view_image: { catalogs: ["views"], readOnly: false, keywords: ["image", "png", "jpg", "snapshot", "export"] },
  crop_image_grid: {
    catalogs: ["views"],
    readOnly: true,
    keywords: ["crop", "grid", "pixel", "coordinates", "zoom", "png", "sheet image", "redraw", "trace"],
  },
  overlay_images: {
    catalogs: ["views"],
    readOnly: true,
    keywords: ["overlay", "compare", "diff", "difference", "rebuilt", "original", "misplaced", "png"],
  },
  image_info: {
    catalogs: ["views"],
    readOnly: true,
    keywords: ["image size", "pixels", "dpi", "px per inch", "png", "sheet export"],
  },
  list_revisions: { catalogs: ["views"], readOnly: true, keywords: ["revision", "sequence", "issue"] },
  create_revision: { catalogs: ["views"], readOnly: false, keywords: ["revision", "issue", "sequence"] },
  update_sheets: {
    catalogs: ["views"],
    readOnly: false,
    keywords: ["sheet", "rename", "renumber", "titleblock", "title block", "revision", "parameter"],
  },
  create_callout: { catalogs: ["views"], readOnly: false, keywords: ["callout", "detail view", "enlarged"] },
  set_crop_region: { catalogs: ["views"], readOnly: false, keywords: ["crop", "crop box", "annotation crop", "extent"] },
  set_view_range: { catalogs: ["views"], readOnly: false, keywords: ["view range", "cut plane", "view depth", "plan"] },
  align_viewports: { catalogs: ["views"], readOnly: false, keywords: ["viewport", "align", "sheet", "layout"] },
  find_viewport_issues: {
    catalogs: ["views"],
    readOnly: true,
    keywords: ["viewport", "sheet", "overlap", "out of bounds", "qa", "layout"],
  },

  // detail library / sheet workflows
  audit_detail_references: {
    catalogs: ["annotate", "views"],
    readOnly: true,
    keywords: ["section cut", "bubble", "detail number", "sheet number", "view reference", "dead", "qa", "library"],
  },
  get_drafting_standards: {
    catalogs: ["annotate", "views"],
    readOnly: true,
    keywords: ["harvest", "office standards", "line style", "text type", "dimension type", "filled region", "pen", "break line", "rebar", "weld", "subtitle", "snapshot", "typical detail"],
  },
  audit_detail_library: {
    catalogs: ["annotate", "views"],
    readOnly: true,
    keywords: ["qa", "check details", "unplaced", "naming", "cad import", "dwg", "overlap", "dimension override", "drawing list", "typical detail", "library"],
  },
  search_detail_library: {
    catalogs: ["views", "annotate", "data"],
    readOnly: false,
    keywords: ["find detail", "search", "typical detail", "library", "note text", "keyword", "index", "drafting view"],
  },
  sync_detail_references: {
    catalogs: ["annotate"],
    readOnly: false,
    keywords: ["section cut", "bubble", "detail number", "sheet number", "renumber", "fix references", "library"],
  },
  create_view_reference: {
    catalogs: ["annotate", "views"],
    readOnly: false,
    keywords: ["reference callout", "reference section", "view reference", "live reference", "drafting"],
  },
  copy_view_contents: {
    catalogs: ["views", "annotate"],
    readOnly: false,
    keywords: ["copy", "paste", "transfer", "library", "drafting", "detail", "other document"],
  },
  copy_drafting_views: {
    catalogs: ["views"],
    readOnly: false,
    keywords: ["insert views from file", "import", "library", "typical detail", "drafting view", "transfer"],
  },
  layout_detail_sheet: {
    catalogs: ["views"],
    readOnly: false,
    keywords: ["sheet", "layout", "grid", "module", "detail number", "viewport", "typical detail", "pack"],
  },
  layout_detail_sheet_grid: {
    catalogs: ["views"],
    readOnly: false,
    destructive: true,
    keywords: ["sheet", "layout", "12-cell grid", "cell", "detail number", "renumber", "typical detail", "pack", "title line", "sheet series", "bubble", "reference", "verify"],
  },

  // CAD link / import / cleanup
  link_cad: {
    catalogs: ["structure", "architecture", "annotate"],
    readOnly: false,
    keywords: ["dwg", "dxf", "cad", "link cad", "import cad", "autocad", "layers", "underlay", "background drawing"],
  },
  link_pdf: {
    catalogs: ["structure", "architecture", "annotate"],
    readOnly: false,
    keywords: ["pdf", "underlay", "image", "link", "import", "drawing", "background"],
  },
  get_cad_geometry: {
    catalogs: ["structure", "annotate"],
    readOnly: true,
    keywords: ["dwg", "dxf", "cad", "layers", "lines", "polylines", "read drawing", "import instance", "coordinates"],
  },
  trace_cad_import: {
    catalogs: ["annotate", "modify"],
    readOnly: false,
    destructive: true,
    keywords: ["dwg", "cad", "explode", "convert", "detail lines", "model lines", "line style", "layer", "cleanup"],
  },
  purge_cad_leftovers: {
    catalogs: ["annotate", "modify"],
    readOnly: false,
    destructive: true,
    keywords: ["dwg", "cad", "purge", "unused", "fill pattern", "filled region type", "cleanup", "import types", "qa"],
  },

  // modify
  operate_element: {
    catalogs: ["modify"],
    readOnly: false,
    destructive: true,
    keywords: ["select", "hide", "isolate", "transparency", "color"],
  },
  color_elements: { catalogs: ["modify"], readOnly: false, keywords: ["colour", "color", "override", "visualize"] },
  delete_element: { catalogs: ["modify"], readOnly: false, destructive: true, keywords: ["remove"] },

  // analyze
  analyze_model_statistics: { catalogs: ["analyze"], readOnly: true, keywords: ["count", "statistics", "health"] },
  get_material_quantities: { catalogs: ["analyze"], readOnly: true, keywords: ["material", "takeoff", "quantity"] },
  export_room_data: { catalogs: ["analyze", "architecture"], readOnly: true, keywords: ["room", "area", "schedule"] },
  query_elements: { catalogs: ["analyze", "core"], readOnly: true, keywords: ["query", "survey", "collector", "elements", "projection", "paging"] },
  export_element_data: { catalogs: ["analyze", "core"], readOnly: true, keywords: ["export", "csv", "json", "takeoff", "element data"] },
  get_rebar_data: { catalogs: ["analyze", "structure"], readOnly: true, keywords: ["rebar", "reinforcement", "bars", "quantity", "length", "verify"] },
  split_element: { catalogs: ["structure"], readOnly: false, destructive: true, keywords: ["split", "beam", "brace", "support", "fraction"] },
  transform_elements: { catalogs: ["modify"], readOnly: false, destructive: true, keywords: ["move", "rotate", "copy", "translate", "bulk transform"] },
  modify_views: { catalogs: ["views"], readOnly: false, destructive: true, keywords: ["rename", "view parameters", "level migration", "schedule audit", "recreate view"] },
  export_ifc: { catalogs: ["core"], readOnly: false, keywords: ["ifc", "export", "link", "bim", "exchange"] },
  compare_documents: {
    catalogs: ["analyze", "core"],
    readOnly: true,
    keywords: ["compare", "diff", "documents", "models", "unique id", "added", "removed", "changed"],
  },
  edit_family: {
    catalogs: ["architecture", "structure"],
    readOnly: false,
    keywords: ["family", "formula", "parameter", "edit", "save as", "reload", "rfa"],
  },

  // data
  store_project_data: { catalogs: ["data"], readOnly: false, keywords: ["save", "project"] },
  store_room_data: { catalogs: ["data"], readOnly: false, keywords: ["save", "room"] },
  query_stored_data: { catalogs: ["data"], readOnly: true, keywords: ["database", "project", "room"] },

  // automation
  send_code_to_revit: {
    catalogs: ["automation"],
    readOnly: false,
    destructive: true,
    keywords: ["csharp", "c#", "script", "execute", "api"],
  },
};
