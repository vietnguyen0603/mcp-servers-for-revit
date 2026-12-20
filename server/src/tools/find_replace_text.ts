import { z } from "zod";
import { idSchema } from "../utils/idInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { absoluteFilePathSchema } from "../utils/pathSchemas.js";

export const findReplaceTextShape = {
  scope: z
    .object({
      viewId: idSchema.optional().describe("Single view id to search"),
      viewIds: z.array(idSchema).min(1).optional().describe("View ids to search"),
      allViews: z.boolean().optional().describe("Search every view in the document (default: the active view)"),
    })
    .optional()
    .describe("Where to search for the text"),
  document: z.string().min(1).max(1024).optional().describe("Title substring of the open document (default: the active document)"),
  find: z.string().min(1).max(1024).describe("Text to find"),
  replace: z.string().max(1024).describe("Replacement text"),
  caseSensitive: z.boolean().default(false).describe("Case-sensitive matching"),
  wholeWord: z.boolean().default(false).describe("Match whole words only"),
  includeGrouped: z.boolean().default(true).describe("Also edit TextNotes inside model groups"),
  dryRun: z.boolean().default(true).describe("Report matches without applying them"),
  maxReplacements: z.number().int().min(1).max(5000).default(5000).describe("Safety cap on applied replacements"),
  outFile: absoluteFilePathSchema.optional().describe("Absolute path on the Revit machine for the full match/change report"),
};

export function registerFindReplaceTextTool(server: McpServer) {
  server.tool(
    "find_replace_text",
    "Find and replace TextNote text while preserving formatting. Defaults to a dry run in the active view; set scope.allViews:true to search every view. Set dryRun:false only after reviewing the report.",
    findReplaceTextShape,
    async (args) => sendDocumentationCommand("find_replace_text", args, 600000)
  );
}
