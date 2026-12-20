import { z } from "zod";
import { signedIdSchema } from "../utils/idInput.js";
import { wireLengthSchema } from "../utils/lengthInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerCreateLineBasedElementTool(server: McpServer) {
  server.tool(
    "create_line_based_element",
    "Create one or more line-based elements in Revit such as walls, beams, or pipes. Supports batch creation with detailed parameters including family type ID, start and end points, thickness, height, and level information. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted). Walls: with typeId the type is used as is; without typeId a basic wall type of exactly `thickness` mm is found or created; structural:true makes it a structural wall; when a level sits exactly at baseLevel+baseOffset+height the wall top is attached to it. Beams (OST_StructuralFraming): place on the level at baseLevel (top-justified); thickness/height are ignored - choose the section with typeId (see create_family_type).",
    {
      data: z
        .array(
          z.object({
            category: z
              .string()
              .describe("Revit built-in category (e.g., OST_Walls, OST_StructuralFraming, OST_DuctCurves)"),
            typeId: signedIdSchema
              .optional()
              .describe("The ID of the family type to create."),
            locationLine: z
              .object({
                p0: z.object({
                  x: wireLengthSchema.describe("X coordinate of start point (wire unit)"),
                  y: wireLengthSchema.describe("Y coordinate of start point (wire unit)"),
                  z: wireLengthSchema.describe("Z coordinate of start point (wire unit)"),
                }),
                p1: z.object({
                  x: wireLengthSchema.describe("X coordinate of end point (wire unit)"),
                  y: wireLengthSchema.describe("Y coordinate of end point (wire unit)"),
                  z: wireLengthSchema.describe("Z coordinate of end point (wire unit)"),
                }),
              })
              .describe("The line defining the element's location"),
            structural: z.boolean().optional().describe("Walls: structural usage (default false)"),
            thickness: wireLengthSchema.describe("Thickness/width of the element (e.g., wall thickness; wire unit)"),
            height: wireLengthSchema.describe("Height of the element (e.g., wall height; wire unit)"),
            baseLevel: wireLengthSchema.describe("Base level height (wire unit)"),
            baseOffset: wireLengthSchema.describe("Offset from the base level (wire unit)"),
          })
        )
        .describe("Array of line-based elements to create"),
    },
    async (args, extra) => {
      const params = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "create_line_based_element",
            params
          );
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
              text: `Create line-based element failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
