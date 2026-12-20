import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { levelListSchema } from "../utils/elementFilterSchemas.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wireLengthSchema, wireNonNegativeLengthSchema, wirePoint3LengthSchema } from "../utils/lengthInput.js";

const targetsShape = { elementIds: z.array(elementIdSchema).min(1).max(100000).optional(), levels: levelListSchema.optional(), typeNameEquals: z.string().min(1).max(1024).optional(), markStartsWith: z.string().min(1).max(1024).optional() };
export const splitElementShape = {
  targets: z.object(targetsShape), mode: z.enum(["fraction", "point", "support"]),
  items: z.array(z.object({ elementId: elementIdSchema, fraction: z.number().finite().gt(0).lt(1) })).max(100000).optional(),
  fraction: z.number().finite().gt(0).lt(1).optional(), point: wirePoint3LengthSchema.optional().describe("Split point (wire unit)"),
  supportOptions: z.object({ zOffset: wireLengthSchema.optional().describe("Z offset (wire unit)"), minSupportWidth: wireNonNegativeLengthSchema.optional().describe("Minimum support width (wire unit)"), excludeInteriorMargin: wireNonNegativeLengthSchema.optional().describe("Interior margin excluded (wire unit)") }).optional(),
  dryRun: z.boolean().optional().default(true),
};
export const splitElementSchema = z.object(splitElementShape).superRefine((value, ctx) => {
  if (!value.targets.elementIds?.length && !value.targets.levels?.length && !value.targets.typeNameEquals && !value.targets.markStartsWith) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["targets"], message: "targets requires a selector" });
  if (value.mode === "fraction" && !value.items && value.fraction === undefined) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["fraction"], message: "fraction mode requires items or fraction" });
  if (value.mode === "fraction" && value.items && value.fraction !== undefined) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["fraction"], message: "items and fraction are mutually exclusive" });
  if (value.mode === "point" && !value.point) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["point"], message: "point mode requires point" });
});
export type SplitElementArgs = z.infer<typeof splitElementSchema>;

export function registerSplitElementTool(server: McpServer) {
  server.tool("split_element", "Split structural framing or braces at fractions, points, or detected supports; points, offsets, widths and lengths: Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted). dryRun defaults to true and reports planned splits without changing the model.", splitElementShape, async (args) => {
    if (args.mode === "fraction" && !args.items && args.fraction === undefined) return { content: [{ type: "text" as const, text: "split_element: fraction mode requires items or fraction." }], isError: true };
    if (args.mode === "point" && !args.point) return { content: [{ type: "text" as const, text: "split_element: point mode requires point." }], isError: true };
    return sendDocumentationCommand("split_element", args, 600000);
  });
}
