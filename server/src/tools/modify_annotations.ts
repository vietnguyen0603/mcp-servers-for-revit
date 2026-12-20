import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import {
  elementIdSchema,
  parameterValuesSchema,
  sendDocumentationCommand,
} from "../utils/documentationSchemas.js";
import { wirePoint3LengthSchema as point3LengthSchema } from "../utils/lengthInput.js";
import { leaderAttachmentSchema, textNoteLeadersSchema } from "./create_text_note.js";
import { dimensionSegmentsTextSchema, dimensionTextSchema } from "../utils/dimensionSchemas.js";

const elementIds = z.array(elementIdSchema).min(1).max(1000).describe("Elements to change");

const curveFields = {
  start: point3LengthSchema.describe("Start point (wire unit; unit strings accepted)"),
  end: point3LengthSchema.describe("End point"),
  mid: point3LengthSchema.optional().describe("A point on the arc between start and end (arcs only)"),
};

/** Target curve for setCurve / copy: a line start->end, or an arc through mid. */
export const curveTargetSchema = z.object(curveFields).strict();

const operationSchema = z.discriminatedUnion("action", [
  z.object({ action: z.literal("move"), elementIds, delta: point3LengthSchema.describe("Translation (wire unit)") }).strict(),
  z
    .object({
      action: z.literal("copy"),
      elementIds,
      delta: point3LengthSchema.optional().describe("Offset of the copies (wire unit)"),
      curve: curveTargetSchema
        .optional()
        .describe("Copy one line-based detail item / detail line in place and give the copy this start/end (mid = arc)"),
      copyTo: z
        .array(curveTargetSchema)
        .min(1)
        .max(500)
        .optional()
        .describe("Like curve, one copy per entry (e.g. many arrows/break lines from one hand-placed item)"),
    })
    .strict()
    .describe(
      "Copy elements by delta; or copy ONE line-based detail item (e.g. an arrow or break line family that cannot be placed directly) or detail line to new start/end via curve/copyTo"
    ),
  z
    .object({
      action: z.literal("rotate"),
      elementIds,
      center: point3LengthSchema.describe("Rotation centre (wire unit)"),
      angleDeg: z.number().finite().describe("Counter-clockwise angle in the view plane"),
    })
    .strict(),
  z.object({ action: z.literal("delete"), elementIds }).strict(),
  z.object({ action: z.literal("setText"), elementIds, text: z.string().min(1).max(4096) }).strict(),
  z
    .object({
      action: z.literal("setLineStyle"),
      elementIds,
      lineStyle: z.string().min(1).max(256).describe("Lines subcategory, e.g. '<Thin Lines>'"),
    })
    .strict(),
  z
    .object({
      action: z.literal("setLine"),
      elementIds: z.array(elementIdSchema).length(1),
      start: point3LengthSchema,
      end: point3LengthSchema,
    })
    .strict()
    .describe("Move the endpoints of one straight detail line (wire unit)"),
  z
    .object({
      action: z.literal("setCurve"),
      elementIds,
      ...curveFields,
    })
    .strict()
    .describe(
      "Set the location curve of line-based detail items (FamilyInstance LocationCurve) and detail lines/arcs (wire unit; points are snapped to each element's own sketch plane). Give mid for an arc through start, mid, end"
    ),
  z
    .object({
      action: z.literal("setType"),
      elementIds,
      typeId: elementIdSchema.optional(),
      typeName: z.string().min(1).max(256).optional(),
    })
    .strict()
    .describe("Change the type of text notes, dimensions, filled regions or detail components"),
  z.object({ action: z.literal("setParameters"), elementIds, parameters: parameterValuesSchema }).strict(),
  z
    .object({
      action: z.literal("addLeaders"),
      elementIds,
      leaders: textNoteLeadersSchema,
      leaderLeftAttachment: leaderAttachmentSchema.optional(),
      leaderRightAttachment: leaderAttachmentSchema.optional(),
    })
    .strict()
    .describe("Text notes only: add leaders ({end, elbow?, side?, shape?} in wire unit, same as create_text_note)"),
  z
    .object({
      action: z.literal("setLeaders"),
      elementIds,
      leaders: textNoteLeadersSchema,
      leaderLeftAttachment: leaderAttachmentSchema.optional(),
      leaderRightAttachment: leaderAttachmentSchema.optional(),
    })
    .strict()
    .describe("Text notes only: replace all leaders with the given ones"),
  z.object({ action: z.literal("removeLeaders"), elementIds }).strict().describe("Text notes only: remove all leaders"),
  z
    .object({
      action: z.literal("setDimensionText"),
      elementIds,
      text: dimensionTextSchema.optional(),
      segments: dimensionSegmentsTextSchema.optional(),
    })
    .strict()
    .describe(
      "Set dimension value override/prefix/suffix/above/below, text position (wire unit) and leader ('text' = all segments, 'segments' = by index)"
    ),
  z
    .object({
      action: z.literal("mirror"),
      elementIds,
      axis: z.object({ start: point3LengthSchema, end: point3LengthSchema }).strict().describe("Mirror axis in the view plane (wire unit)"),
      copy: z.boolean().optional().default(false).describe("Keep the originals and mirror copies"),
    })
    .strict()
    .describe("Mirror about an axis line in the view plane"),
  z
    .object({ action: z.literal("flip"), elementIds })
    .strict()
    .describe(
      "Flip detail components in place: line-based items reverse their line direction (a break line then masks the other side), point-based items flip hand/facing or mirror about their own vertical axis"
    ),
]);

export function registerModifyAnnotationsTool(server: McpServer) {
  server.tool(
    "modify_annotations",
    "Edit 2D elements in views and drafting views: move, copy (by delta, or one line-based item/detail line to new start/end with curve/copyTo), rotate, delete, setText (text notes), setLineStyle (detail lines), setLine (endpoints of one detail line), setCurve (new start/end/mid of line-based detail items such as arrows or break lines, and of detail lines/arcs), setType (text/dimension/filled region/detail component types), setParameters, setDimensionText (dimension override/prefix/suffix/above/below, text position and leader), addLeaders/setLeaders/removeLeaders (text notes), mirror (about an axis, optionally as copies) and flip (detail components; flipping a break line swaps its masked side). Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted); on sheets coordinates are paper mm; use get_view_annotations to find ids and current geometry. All operations are one undo step; each reports its own success.",
    {
      operations: z
        .array(operationSchema)
        .min(1)
        .max(500)
        .superRefine((ops, ctx) =>
          ops.forEach((op, i) => {
            if (op.action === "setType" && op.typeId === undefined && op.typeName === undefined) {
              ctx.addIssue({ code: z.ZodIssueCode.custom, path: [i], message: "setType needs typeId or typeName" });
            }
            if (op.action === "copy") {
              const modes = [op.delta, op.curve, op.copyTo].filter((v) => v !== undefined).length;
              if (modes !== 1) {
                ctx.addIssue({ code: z.ZodIssueCode.custom, path: [i], message: "copy needs exactly one of delta, curve or copyTo" });
              } else if (op.delta === undefined && op.elementIds.length !== 1) {
                ctx.addIssue({ code: z.ZodIssueCode.custom, path: [i], message: "copy with curve/copyTo takes exactly one element" });
              }
            }
            if (op.action === "setDimensionText" && !op.text && !op.segments) {
              ctx.addIssue({ code: z.ZodIssueCode.custom, path: [i], message: "setDimensionText needs text or segments" });
            }
          })
        ),
    },
    async (args) => sendDocumentationCommand("modify_annotations", args)
  );
}
