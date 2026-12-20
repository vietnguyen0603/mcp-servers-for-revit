import { z } from "zod";
import { signedIdSchema } from "../utils/idInput.js";
import { wireLengthSchema } from "../utils/lengthInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerCreatePointBasedElementTool(server: McpServer) {
  server.tool(
    "create_point_based_element",
    "Create one or more point-based elements in Revit such as doors, windows, furniture, structural columns and isolated footings/pile caps. Supports batch creation with detailed parameters including family type ID, position, dimensions, and level information. "+
    "Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted). Elevation rule for every category: the element sits on the level nearest to baseLevel (an elevation) plus baseOffset; locationPoint.z is ignored for level-based placement. Columns span from that base up `height` (top level = nearest level at the top). Footings are created as structural footings with their top at baseLevel+baseOffset.",
    {
      data: z
        .array(
          z.object({
            name: z
              .string()
              .describe("Description of the element (e.g., door, window)"),
            typeId: signedIdSchema
              .optional()
              .describe("The ID of the family type to create."),
            locationPoint: z
              .object({
                x: wireLengthSchema.describe("X coordinate (wire unit)"),
                y: wireLengthSchema.describe("Y coordinate (wire unit)"),
                z: wireLengthSchema.describe("Z coordinate (wire unit)"),
              })
              .describe(
                "The position coordinates where the element will be placed"
              ),
            width: wireLengthSchema.describe("Width of the element (wire unit)"),
            depth: wireLengthSchema.optional().describe("Depth of the element (wire unit)"),
            height: wireLengthSchema.describe("Height of the element (wire unit)"),
            baseLevel: wireLengthSchema.describe("Base level height (wire unit)"),
            baseOffset: wireLengthSchema.describe("Offset from the base level (wire unit)"),
            rotation: z
              .number()
              .optional()
              .describe("Rotation angle in degrees (0-360)"),
            hostWallId: signedIdSchema
              .optional()
              .describe(
                "The ElementId of a specific wall to use as host for doors/windows. " +
                "If not provided, the nearest wall will be auto-detected."
              ),
            facingFlipped: z
              .boolean()
              .optional()
              .default(false)
              .describe(
                "Whether to flip the facing direction of the door/window. " +
                "When true, the element faces the opposite side of the wall."
              ),
          })
        )
        .describe("Array of point-based elements to create"),
    },
    async (args, extra) => {
      const params = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "create_point_based_element",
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
              text: `Create point-based element failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
