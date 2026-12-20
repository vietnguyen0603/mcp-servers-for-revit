import { z } from "zod";
import { signedIdSchema } from "../utils/idInput.js";
import { wireLengthSchema } from "../utils/lengthInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerCreateRoomTool(server: McpServer) {
  server.tool(
    "create_room",
    "Create and place rooms in Revit at specified locations. Rooms are placed within enclosed wall boundaries and can be named and numbered. The location point should be inside an enclosed area bounded by walls. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    {
      data: z
        .array(
          z.object({
            name: z
              .string()
              .describe("Room name (e.g., 'Server Room', 'Kitchen', 'Office')"),
            number: z
              .string()
              .optional()
              .describe("Room number (e.g., '101', 'A-01')"),
            location: z
              .object({
                x: wireLengthSchema.describe("X coordinate (wire unit; should be inside enclosed walls)"),
                y: wireLengthSchema.describe("Y coordinate (wire unit; should be inside enclosed walls)"),
                z: wireLengthSchema.describe("Z coordinate (wire unit; typically 0 or level elevation)"),
              })
              .describe(
                "The location point where the room will be placed - must be inside an enclosed area"
              ),
            levelId: signedIdSchema
              .optional()
              .describe("Revit Level ElementId. If not provided, uses the nearest level to the Z coordinate"),
            upperLimitId: signedIdSchema
              .optional()
              .describe("Upper limit Level ElementId for room height"),
            limitOffset: wireLengthSchema.optional().describe("Offset from upper limit (wire unit)"),
            baseOffset: wireLengthSchema.optional().describe("Offset from base level (wire unit)"),
            department: z
              .string()
              .optional()
              .describe("Department the room belongs to"),
            comments: z
              .string()
              .optional()
              .describe("Additional comments for the room"),
          })
        )
        .describe("Array of rooms to create"),
    },
    async (args, extra) => {
      const params = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("create_room", params);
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
              text: `Create room failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
