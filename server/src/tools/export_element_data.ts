import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { queryElementsShape } from "./query_elements.js";

export const exportElementDataShape = {
  ...queryElementsShape,
  path: z.string().min(1).max(1024).describe("Absolute CSV or JSON output path"),
  format: z.enum(["csv", "json"]).optional(), delimiter: z.string().min(1).max(32).optional().default(";"),
  inlineMax: z.number().int().min(0).max(20000).optional().default(50), overwrite: z.boolean().optional().default(false),
};
export const exportElementDataSchema = z.object(exportElementDataShape);
export type ExportElementDataArgs = z.infer<typeof exportElementDataSchema>;

export function registerExportElementDataTool(server: McpServer) {
  server.tool("export_element_data", "Export the same read-only element query to CSV or JSON on disk; model coordinates and distances use the active wire unit (millimetres for metric projects, feet for imperial projects). File output does not modify the Revit model. Returns path, bytes, columns and up to inlineMax records.", exportElementDataShape, async (args) => sendDocumentationCommand("export_element_data", args, 600000));
}
