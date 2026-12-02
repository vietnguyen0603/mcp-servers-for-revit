import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

export function registerCleanupDraftingViewsTool(server: McpServer) {
  server.tool(
    "cleanup_drafting_views",
    "Find and delete DraftingView views by id or case-insensitive name substring. It only deletes matching DraftingView views and never deletes elements owned by views. dryRun reports matching views without deleting them.",
    {
      viewIds: z.array(elementIdSchema).min(1).max(5000).optional().describe("Drafting view ids to consider"),
      nameContains: z.string().max(256).optional().describe("Case-insensitive drafting-view name substring"),
      dryRun: z.boolean().default(false).describe("Report matches without deleting"),
    },
    async (args) => sendDocumentationCommand("cleanup_drafting_views", args)
  );
}
