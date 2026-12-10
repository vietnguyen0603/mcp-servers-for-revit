import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { sendDocumentationCommand } from "../utils/documentationSchemas.js";

// Element ids travel as strings on this command's wire contract (positive integer digits only).
const sheetIdStringSchema = z.string().regex(/^[1-9]\d*$/, "Element id must be a positive integer string");

export function registerFindViewportIssuesTool(server: McpServer) {
  server.tool(
    "find_viewport_issues",
    "Read-only sheet layout QA (no transaction): reports viewports that extend outside their sheet's boundary and viewports that overlap each other. Checks all sheets by default, or only the given sheetIds. Coordinates are sheet millimetres; each issue carries bboxMm so the caller can feed corrected positions straight into update_viewports or place_viewport. Complements find_tag_overlaps (overlapping tags) and audit_detail_library (detail-library text overlaps).",
    {
      sheetIds: z
        .array(sheetIdStringSchema)
        .max(200)
        .optional()
        .describe("Sheets to check, as element-id strings (default: all sheets)"),
      toleranceMm: z
        .number()
        .finite()
        .min(0)
        .optional()
        .default(0)
        .describe("Issues smaller than this many millimetres are ignored"),
    },
    async (args) => sendDocumentationCommand("find_viewport_issues", args)
  );
}
