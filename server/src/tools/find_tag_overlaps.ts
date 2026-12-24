import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

export function registerFindTagOverlapsTool(server: McpServer) {
  server.tool(
    "find_tag_overlaps",
    "Read-only annotation QA for one view. Reports bounding-box overlaps and, by default, native leaders (and detail lines whose line style name contains 'leader' or 'arrow') that cross other leaders, text/tag boxes, or actual dimension lines, end loose, or exceed the requested paper length. Leader points use the project's normal wire unit; thresholds and measured leader values use paper millimetres. Nothing is moved.",
    {
      viewId: elementIdSchema.optional().describe("View to check (default active view)"),
      categories: z
        .array(z.string().min(1).max(256))
        .max(32)
        .optional()
        .describe(
          "Annotation categories to compare, e.g. OST_StructuralFramingTags, OST_Dimensions, 'Text Notes' (default: all element tags, room tags and text notes)"
        ),
      toleranceMm: z
        .number()
        .min(0)
        .max(100)
        .optional()
        .default(0)
        .describe("Clearance (paper mm); extents closer than this count as overlapping"),
      includeModelElements: z
        .boolean()
        .optional()
        .default(false)
        .describe("Also report annotations overlapping model elements of modelCategories"),
      modelCategories: z
        .array(z.string().min(1).max(256))
        .max(32)
        .optional()
        .describe("Model categories to check against when includeModelElements is true, e.g. OST_StructuralColumns"),
      checkLeaders: z.boolean().optional().default(true).describe("Also check native leaders and detail lines drawn in a leader line style"),
      maxLeaderLengthMm: z
        .number()
        .min(0)
        .max(500)
        .optional()
        .default(75)
        .describe("Maximum total leader polyline length in paper mm (finished details: median 29, 95% under 63)"),
      leaderEndToleranceMm: z
        .number()
        .min(0)
        .max(25)
        .optional()
        .default(1.5)
        .describe("Paper-mm distance within which a leader end counts as touching visible geometry"),
      maxPairs: z.number().int().min(1).max(10000).optional().default(500).describe("Maximum pairs to return"),
    },
    async (args) => {
      if (args.includeModelElements && !args.modelCategories?.length) {
        return {
          content: [{ type: "text" as const, text: "find_tag_overlaps: modelCategories is required when includeModelElements is true." }],
          isError: true,
        };
      }
      return sendDocumentationCommand("find_tag_overlaps", args);
    }
  );
}
