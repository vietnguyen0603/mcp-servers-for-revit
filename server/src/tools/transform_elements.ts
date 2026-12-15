import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementFilterShape, levelListSchema } from "../utils/elementFilterSchemas.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

const vector = z.object({ x: z.number().finite(), y: z.number().finite(), z: z.number().finite() });
const targets = { elementIds: z.array(elementIdSchema).min(1).max(100000).optional(), categories: elementFilterShape.categories, levels: levelListSchema.optional(), typeNameEquals: z.string().min(1).max(1024).optional() };
export const transformElementsShape = {
  targets: z.object(targets), action: z.enum(["move", "rotate", "copy"]), delta: vector.optional(), steps: z.array(vector).max(100000).optional(),
  angle: z.number().finite().optional(), about: z.object({ x: z.number().finite(), y: z.number().finite() }).optional(), translateZWithLevel: z.boolean().optional(), dryRun: z.boolean().optional().default(true),
};
export const transformElementsSchema = z.object(transformElementsShape).superRefine((value, ctx) => {
  if (!value.targets.elementIds?.length && !value.targets.categories?.length && !value.targets.levels?.length && !value.targets.typeNameEquals) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["targets"], message: "targets requires a selector" });
  if (value.action === "move" && !value.delta) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["delta"], message: "move requires delta" });
  if (value.action === "rotate" && value.angle === undefined) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["angle"], message: "rotate requires angle" });
  if (value.action === "copy" && !value.delta && !value.steps) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["delta"], message: "copy requires delta or steps" });
});
export type TransformElementsArgs = z.infer<typeof transformElementsSchema>;

export function registerTransformElementsTool(server: McpServer) {
  server.tool("transform_elements", "Bulk move, rotate, or copy elements; vectors and rotation centers use the active wire unit (millimetres for metric projects, feet for imperial projects) and angles are degrees. dryRun defaults to true and reports planned changes without modifying the model.", transformElementsShape, async (args) => {
    if (args.action === "move" && !args.delta) return { content: [{ type: "text" as const, text: "transform_elements: move requires delta." }], isError: true };
    if (args.action === "rotate" && args.angle === undefined) return { content: [{ type: "text" as const, text: "transform_elements: rotate requires angle." }], isError: true };
    if (args.action === "copy" && !args.delta && !args.steps) return { content: [{ type: "text" as const, text: "transform_elements: copy requires delta or steps." }], isError: true };
    return sendDocumentationCommand("transform_elements", args, 600000);
  });
}
