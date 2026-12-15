import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { levelListSchema } from "../utils/elementFilterSchemas.js";
import { elementIdSchema, point3Schema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

const targetsShape = { elementIds: z.array(elementIdSchema).min(1).max(100000).optional(), levels: levelListSchema.optional(), typeNameEquals: z.string().min(1).max(1024).optional(), markStartsWith: z.string().min(1).max(1024).optional() };
export const splitElementShape = {
  targets: z.object(targetsShape), mode: z.enum(["fraction", "point", "support"]),
  items: z.array(z.object({ elementId: elementIdSchema, fraction: z.number().finite().gt(0).lt(1) })).max(100000).optional(),
  fraction: z.number().finite().gt(0).lt(1).optional(), point: point3Schema.optional(),
  supportOptions: z.object({ zOffset: z.number().finite().optional(), minSupportWidth: z.number().finite().nonnegative().optional(), excludeInteriorMargin: z.number().finite().nonnegative().optional() }).optional(),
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
  server.tool("split_element", "Split structural framing or braces at fractions, points, or detected supports; all points, offsets, widths and lengths use the active wire unit (millimetres for metric projects, feet for imperial projects). dryRun defaults to true and reports planned splits without changing the model.", splitElementShape, async (args) => {
    if (args.mode === "fraction" && !args.items && args.fraction === undefined) return { content: [{ type: "text" as const, text: "split_element: fraction mode requires items or fraction." }], isError: true };
    if (args.mode === "point" && !args.point) return { content: [{ type: "text" as const, text: "split_element: point mode requires point." }], isError: true };
    return sendDocumentationCommand("split_element", args, 600000);
  });
}
