import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

export function registerGetViewDetailsTool(server: McpServer) {
  server.tool(
    "get_view_details",
    "Read detailed properties for selected views or views whose names contain text. Returns id, name, viewType, isTemplate, scale, level, viewTemplateId, cropBox (null when absent or inactive), cropActive, cropVisible, and model-space bounding box (null when no box). Model coordinates and elevations use the active wire unit (millimetres for metric projects, feet for imperial projects).",
    {
      viewIds: z.array(elementIdSchema).min(1).max(5000).optional().describe("View ids to inspect"),
      nameContains: z.string().max(256).optional().describe("Case-insensitive view-name substring"),
      limit: z.number().int().min(1).max(5000).default(100).describe("Maximum views to return"),
    },
    async (args) => sendDocumentationCommand("get_view_details", args)
  );
}
