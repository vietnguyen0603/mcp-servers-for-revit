import { z } from "zod";
import { signedIdSchema } from "../utils/idInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wirePoint3LengthSchema as point3LengthSchema, wirePositiveLengthSchema } from "../utils/lengthInput.js";
import { dimensionSegmentsTextSchema, dimensionTextSchema } from "../utils/dimensionSchemas.js";

const referenceSchema = z
  .object({
    elementId: elementIdSchema.describe("Detail line/arc, model line, wall, grid, detail component..."),
    end: z
      .enum(["curve", "start", "end", "center", "left", "right", "front", "back", "top", "bottom"])
      .optional()
      .default("curve")
      .describe(
        "Which reference of the element: 'curve' = the line itself (must be perpendicular to the dimension), 'start'/'end' = curve end points; for family instances (detail components) 'center' or a named reference plane"
      ),
  })
  .strict();

const dimensionSchema = z
  .object({
    startPoint: point3LengthSchema
      .optional()
      .describe("Start of the measured span (wire unit). With endPoint it sets the dimension direction"),
    endPoint: point3LengthSchema.optional().describe("End of the measured span (wire unit)"),
    linePoint: point3LengthSchema
      .optional()
      .describe("A point the dimension line passes through (wire unit); defaults to startPoint"),
    references: z
      .array(referenceSchema)
      .min(2)
      .max(200)
      .optional()
      .describe(
        "Explicit references in chain order; one dimension gets one segment per gap (e.g. 3\" 3\" 2\" 2\" 3\" 3\"). Needs startPoint/endPoint or linePoint"
      ),
    elementIds: z
      .array(elementIdSchema)
      .max(200)
      .optional()
      .describe("At least 2 model elements (walls, doors, windows, grids) whose faces aligned with startPoint->endPoint are dimensioned"),
    dimensionType: z
      .string()
      .min(1)
      .max(256)
      .optional()
      .describe("Linear dimension type name: exact match (case-insensitive) first, then a unique partial match"),
    dimensionStyleId: signedIdSchema
      .optional()
      .describe("Dimension type element id; wins over dimensionType. Prefer this to avoid picking a similar type"),
    viewId: signedIdSchema.optional().describe("View to dimension in; default the active view"),
    snapToleranceMm: wirePositiveLengthSchema(1000)
      .optional()
      .describe("Model-space search radius for point snapping (wire unit; the Mm name is historical; default 2 paper mm x view scale)"),
    text: dimensionTextSchema.optional(),
    segments: dimensionSegmentsTextSchema.optional(),
  })
  .superRefine((d, ctx) => {
    const issue = (message: string) => ctx.addIssue({ code: z.ZodIssueCode.custom, message });
    if ((d.startPoint === undefined) !== (d.endPoint === undefined)) issue("startPoint and endPoint go together");
    const elementCount = d.elementIds?.length ?? 0;
    if (elementCount === 1) issue("elementIds needs at least 2 elements");
    if (d.references && elementCount > 0) issue("Use either references or elementIds, not both");
    const hasSpan = d.startPoint !== undefined && d.endPoint !== undefined;
    if (d.references ? !hasSpan && !d.linePoint : !hasSpan)
      issue(d.references ? "references need startPoint/endPoint or linePoint" : "startPoint and endPoint are required");
  });

export function registerCreateDimensionsTool(server: McpServer) {
  server.tool(
    "create_dimensions",
    "Create linear dimensions in a view, drafting view or plan. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted). Three ways to pick what is measured: (1) references: explicit element references in chain order - in drafting/detail views reference detail lines ('curve' for lines perpendicular to the dimension, 'start'/'end' for line end points) to build one multi-segment chain; (2) startPoint/endPoint alone: each point snaps to the nearest detail line, line end point or detail component within snapToleranceMm, and the call fails instead of creating a 0 or single-reference dimension; (3) elementIds: faces of walls/doors/windows along startPoint->endPoint. Set text overrides/prefix/suffix/above/below with 'text' (all segments) or 'segments' (per index); 'position' (wire unit) moves a value's text, e.g. out of a tight space, and 'leader' toggles the dimension's text leader. Pass dimensionStyleId (type id from get_view_annotations or a type listing) to avoid resolving a similarly named type such as '... - Blank'. Returns per dimension: id, segment count, values in the wire unit, referenced element ids and text warnings.",
    {
      dimensions: z.array(dimensionSchema).min(1).max(200).describe("Dimensions to create"),
    },
    async (args) => sendDocumentationCommand("create_dimensions", args)
  );
}
