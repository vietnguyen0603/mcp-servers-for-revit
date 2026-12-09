import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { absoluteFilePathSchema } from "../utils/pathSchemas.js";

export const compareDocumentsShape = {
  documentA: z.string().min(1).max(1024).optional().describe("Title substring of the first open model document"),
  documentB: z.string().min(1).max(1024).optional().describe("Title substring of the second open model document"),
  view: z
    .object({
      nameOrId: z
        .union([z.string().min(1).max(1024), z.number().int().positive()])
        .optional()
        .describe("View name or id, resolved by name in each document"),
    })
    .optional()
    .describe("Restrict the comparison to one view (default: the whole model)"),
  categories: z.array(z.string().min(1).max(128)).optional().describe("Restrict the comparison to these categories"),
  compareParameters: z
    .array(z.string().min(1).max(1024))
    .optional()
    .describe("Extra parameter names to diff per matched element (default: Mark, Type name, category)"),
  outFile: absoluteFilePathSchema.optional().describe("Absolute path on the Revit machine for the full diff"),
};

export function registerCompareDocumentsTool(server: McpServer) {
  server.tool(
    "compare_documents",
    "Compare two open Revit model documents by element UniqueId and report added, removed and changed elements. Optionally restrict to a view, categories, or extra parameter names. Read-only; use outFile for large diffs.",
    compareDocumentsShape,
    async (args) => sendDocumentationCommand("compare_documents", args, 300000)
  );
}
