import { z } from "zod";
import { wireLengthSchema, wirePositiveLengthSchema } from "../utils/lengthInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerCreateGridTool(server: McpServer) {
  server.tool(
    "create_grid",
    "Create a grid system in Revit with smart spacing generation. Supports both X-axis (vertical) and Y-axis (horizontal) grids with customizable naming styles (alphabetic A,B,C or numeric 1,2,3). "+
      "Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    {
      xCount: z
        .number()
        .int()
        .positive()
        .describe("Number of grid lines along X-axis (vertical grids)"),
      xSpacing: wirePositiveLengthSchema().describe("Spacing between X-axis grid lines (wire unit)"),
      xStartLabel: z
        .string()
        .default("A")
        .describe("Starting label for X-axis grids (e.g., 'A' or '1')"),
      xNamingStyle: z
        .enum(["alphabetic", "numeric"])
        .default("alphabetic")
        .describe("Naming style for X-axis: 'alphabetic' (A,B,C...) or 'numeric' (1,2,3...)"),
      yCount: z
        .number()
        .int()
        .positive()
        .describe("Number of grid lines along Y-axis (horizontal grids)"),
      ySpacing: wirePositiveLengthSchema().describe("Spacing between Y-axis grid lines (wire unit)"),
      yStartLabel: z
        .string()
        .default("1")
        .describe("Starting label for Y-axis grids (e.g., '1' or 'A')"),
      yNamingStyle: z
        .enum(["alphabetic", "numeric"])
        .default("numeric")
        .describe("Naming style for Y-axis: 'alphabetic' (A,B,C...) or 'numeric' (1,2,3...)"),
      xExtentMin: wireLengthSchema.default(0).describe("Minimum extent along X-axis (wire unit; where Y-axis grids start)"),
      xExtentMax: wireLengthSchema.optional().describe("Maximum extent along X-axis (wire unit; where Y-axis grids end; default 50000 mm when omitted)"),
      yExtentMin: wireLengthSchema.default(0).describe("Minimum extent along Y-axis (wire unit; where X-axis grids start)"),
      yExtentMax: wireLengthSchema.optional().describe("Maximum extent along Y-axis (wire unit; where X-axis grids end; default 50000 mm when omitted)"),
      elevation: wireLengthSchema.default(0).describe("Elevation for grid lines (wire unit, Z-coordinate)"),
      xStartPosition: wireLengthSchema.default(0).describe("Starting position for first X-axis grid (wire unit)"),
      yStartPosition: wireLengthSchema.default(0).describe("Starting position for first Y-axis grid (wire unit)"),
    },
    async (args, extra) => {
      const params = {
        xCount: args.xCount,
        xSpacing: args.xSpacing,
        xStartLabel: args.xStartLabel,
        xNamingStyle: args.xNamingStyle,
        yCount: args.yCount,
        ySpacing: args.ySpacing,
        yStartLabel: args.yStartLabel,
        yNamingStyle: args.yNamingStyle,
        xExtentMin: args.xExtentMin,
        xExtentMax: args.xExtentMax,
        yExtentMin: args.yExtentMin,
        yExtentMax: args.yExtentMax,
        elevation: args.elevation,
        xStartPosition: args.xStartPosition,
        yStartPosition: args.yStartPosition,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("create_grid", params);
        });

        return {
          content: [
            {
              type: "text",
              text: JSON.stringify(response, null, 2),
            },
          ],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create grid failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
