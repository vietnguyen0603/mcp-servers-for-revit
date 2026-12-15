import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

const viewsShape = { ids: z.array(elementIdSchema).max(100000).optional(), nameContains: z.string().max(1024).optional(), type: z.string().max(1024).optional() };
const parameterValues = z.record(z.string().min(1).max(1024), z.union([z.string().max(1024), z.number().finite(), z.boolean()])).refine((values) => Object.keys(values).length <= 64, { message: "At most 64 parameter values" });
const levelMigration = z.object({ from: z.union([z.string().min(1).max(1024), z.number().finite()]), to: z.union([z.string().min(1).max(1024), z.number().finite()]), scope: z.enum(["model", "views", "both"]), removeSourceViews: z.boolean().optional().default(false), skipParameterBuiltIns: z.array(z.string().min(1).max(1024)).max(500).optional() });
export const modifyViewsShape = {
  views: z.object(viewsShape).optional(), rename: z.array(z.object({ viewId: elementIdSchema, name: z.string().min(1).max(1024) })).max(100000).optional(),
  setParameters: z.array(z.object({ viewId: elementIdSchema, values: parameterValues })).max(100000).optional(), levelMigration: levelMigration.optional(), scheduleAudit: z.boolean().optional(), dryRun: z.boolean().optional().default(true),
};
export const modifyViewsSchema = z.object(modifyViewsShape);
export type ModifyViewsArgs = z.infer<typeof modifyViewsSchema>;

export function registerModifyViewsTool(server: McpServer) {
  server.tool("modify_views", "Rename views, set view parameters, migrate levels, or audit schedule filters; level elevations and model distances use the active wire unit (millimetres for metric projects, feet for imperial projects). dryRun defaults to true. Level migration can recreate views and optionally delete source views, so review its report before applying.", modifyViewsShape, async (args) => sendDocumentationCommand("modify_views", args, 600000));
}
