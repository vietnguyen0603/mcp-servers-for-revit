import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

export function registerGetDimensionDetailsTool(server: McpServer) {
  server.tool(
    "get_dimension_details",
    "Read dimensions in a view or by id. Each dimension returns id, ownerViewId, dimensionType name, valueMm, valueFeetInches, and up to 20 references {elementId, mark?}. valueFeetInches is derived from valueMm using 304.8 mm per foot.",
    {
      viewId: elementIdSchema.optional().describe("Restrict to this owner view"),
      dimensionIds: z.array(elementIdSchema).min(1).max(5000).optional().describe("Dimension ids to inspect"),
      limit: z.number().int().min(1).max(5000).optional().describe("Maximum dimensions to return"),
    },
    async (args) => sendDocumentationCommand("get_dimension_details", args)
  );
}
