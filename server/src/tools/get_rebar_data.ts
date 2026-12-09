import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementFilterShape } from "../utils/elementFilterSchemas.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

const hostShape = { ...elementFilterShape, level: z.union([z.string().max(1024), z.number().finite()]).optional() };
export const getRebarDataShape = {
  hosts: z.object(hostShape).optional(), view: z.object({ id: elementIdSchema.optional() }).optional(),
  projection: z.array(z.string().min(1).max(1024)).max(500).optional(), verify: z.boolean().optional().default(false),
};
export const getRebarDataSchema = z.object(getRebarDataShape);
export type GetRebarDataArgs = z.infer<typeof getRebarDataSchema>;

export function registerGetRebarDataTool(server: McpServer) {
  server.tool("get_rebar_data", "Read rebar hosted by structural elements, including lengths in millimetres, quantities, shapes, covers and bounding boxes in millimetres. verify adds host/bar geometry and zero-length checks.", getRebarDataShape, async (args) => sendDocumentationCommand("get_rebar_data", args, 300000));
}
