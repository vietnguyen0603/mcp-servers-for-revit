import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementFilterShape } from "../utils/elementFilterSchemas.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

const text = (max = 1024) => z.string().min(1).max(max);
const level = z.union([z.string().min(1).max(1024), z.number().finite()]);
const viewShape = { id: elementIdSchema.optional(), nameContains: z.string().max(1024).optional() };
const filterSchema = z.object({ parameter: text(), op: z.enum(["equals", "contains", "startsWith", "greaterThan", "lessThan"]), value: z.union([text(), z.number().finite(), z.boolean()]) });
const geometrySchema = z.object({ boundingBox: z.boolean().optional(), location: z.boolean().optional() });

export const queryElementsShape = {
  document: z.string().max(1024).optional(), documentAll: z.boolean().optional(), view: z.object(viewShape).optional(),
  ...elementFilterShape,
  classes: z.array(text()).max(500).optional(),
  filters: z.array(filterSchema).max(64).optional(), level: level.optional(), projection: z.array(text()).max(64).optional(),
  includeGeometry: geometrySchema.optional(), groupBy: z.enum(["level", "type", "category", "markPrefix"]).optional(),
  aggregate: z.object({ parameter: text(), ops: z.array(z.enum(["count", "min", "max", "avg"])).min(1).max(4) }).optional(),
  sort: z.string().max(1024).optional(), limit: z.number().int().min(1).max(20000).optional().default(2000), offset: z.number().int().min(0).max(100000000).optional().default(0),
};
export const queryElementsSchema = z.object(queryElementsShape);
export type QueryElementsArgs = z.infer<typeof queryElementsSchema>;

export function registerQueryElementsTool(server: McpServer) {
  server.tool("query_elements", "Read-only element survey with all distances and coordinates in the active wire unit (millimetres for metric projects, feet for imperial projects). Use sort plus includeGeometry to get deterministic ids for beam naming, then call set_parameters to assign marks (query sorted ids then set_parameters). Returns records, paging totals, optional groups and aggregates.", queryElementsShape, async (args) => sendDocumentationCommand("query_elements", args, 120000));
}
