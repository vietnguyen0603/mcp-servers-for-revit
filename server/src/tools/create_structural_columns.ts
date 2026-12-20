import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { bulkInputShape } from "../utils/bulkInput.js";
import {
  MAX_INLINE_ITEMS,
  hasTypeRef,
  levelRefSchema,
  markSchema,
  runFramingBulk,
  typeRefMessage,
  typeRefShape,
} from "../utils/framingSchemas.js";
import { wireLengthSchema, wirePositiveLengthSchema } from "../utils/lengthInput.js";

export const columnItemSchema = z
  .object({
    ...typeRefShape,
    x: wireLengthSchema.describe("Column location X (wire unit)"),
    y: wireLengthSchema.describe("Column location Y (wire unit)"),
    baseLevel: levelRefSchema,
    topLevel: levelRefSchema.optional(),
    baseOffset: wireLengthSchema.optional().describe("Base offset from baseLevel (wire unit; default 0)"),
    topOffset: wireLengthSchema.optional().describe("Top offset from the top level (wire unit; default 0)"),
    height: wirePositiveLengthSchema()
      .optional()
      .describe(
        "Used when topLevel is omitted (wire unit): the top attaches to the level exactly at base+height, else the column gets that height from its base level"
      ),
    rotationDeg: z.number().finite().optional().describe("Rotation about the column axis in degrees"),
    mark: markSchema.optional(),
    comments: z.string().max(1024).optional(),
  })
  .strict()
  .refine(hasTypeRef, typeRefMessage);

export function registerCreateStructuralColumnsTool(server: McpServer) {
  server.tool(
    "create_structural_columns",
    "Place structural columns by plan point between levels - built for whole buildings (thousands of columns in one call; pass big sets as a CSV/JSON dataFile). " +
      "Type by typeId or familyName + typeName (create sizes first with create_family_type). Levels by name, id or elevation. Without topLevel: height attaches the top to the level at base+height, else an unconnected height; with neither, the top goes to the next level up. " +
      "Each item reports id, baseLevel, topLevel and warnings; failed items do not stop the others. Sent in chunks of 300 (one undo step per chunk). Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    {
      columns: z.array(columnItemSchema).max(MAX_INLINE_ITEMS).optional().describe("Columns to place"),
      ...bulkInputShape,
    },
    async (args) =>
      runFramingBulk("create_structural_columns", "columns", columnItemSchema, {
        items: args.columns,
        dataFile: args.dataFile,
        dataFormat: args.dataFormat,
        summary: args.summary,
      })
  );
}
