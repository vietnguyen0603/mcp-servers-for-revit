import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, point3Schema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

export function registerCreateSpotElevationsTool(server: McpServer) {
  server.tool(
    "create_spot_elevations",
    "Create spot elevations or spot coordinates on element faces in a view. In plan and 3D views the spot goes on the highest upward-facing face (at `point` if it lies on that face, else at the element location or face centre); in sections and elevations a given `point` snaps to the nearest face seen edge-on. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial). Each target succeeds or fails independently.",
    {
      viewId: elementIdSchema.optional().describe("View to annotate (default active view)"),
      kind: z.enum(["Elevation", "Coordinate"]).optional().default("Elevation"),
      targets: z
        .array(
          z.object({
            elementId: elementIdSchema.describe("Element to annotate, e.g. a floor, beam or foundation"),
            point: point3Schema.optional().describe("Point to snap the spot to (wire unit)"),
            bend: point3Schema.optional().describe("Leader bend point (wire unit)"),
            leaderEnd: point3Schema.optional().describe("Leader end / symbol location (wire unit)"),
            hasLeader: z.boolean().optional().default(false),
          })
        )
        .min(1)
        .max(500),
      spotTypeId: elementIdSchema.optional().describe("Spot elevation or spot coordinate type to use"),
    },
    async (args) => sendDocumentationCommand("create_spot_elevations", args)
  );
}
