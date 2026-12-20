import { z } from "zod";
import { signedIdSchema } from "../utils/idInput.js";
import { wireLengthSchema } from "../utils/lengthInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

export function registerCreateSurfaceBasedElementTool(server: McpServer) {
  server.tool(
    "create_surface_based_element",
    "Create one or more surface-based elements in Revit such as floors, ceilings, or roofs. Supports batch creation with detailed parameters including family type ID, boundary lines, thickness, and level information. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted). Floors: with typeId the type is used as is (a warning reports a thickness mismatch); without typeId a floor type of exactly `thickness` mm is found or created ('Generic - <t>mm'). Set structural:true for structural slabs. Only an outer loop is supported (no openings yet).",
    {
      data: z
        .array(
          z.object({
            name: z
              .string()
              .describe("Description of the element (e.g., floor, ceiling)"),
            category: z
              .enum(["OST_Floors", "OST_Ceilings", "OST_Roofs"])
              .optional()
              .describe("The Revit built-in category for the element. Use OST_Floors for floors, OST_Ceilings for ceilings, OST_Roofs for roofs. If not specified, will be determined from typeId."),
            typeId: signedIdSchema
              .optional()
              .describe("The ID of the family type to create."),
            boundary: z
              .object({
                outerLoop: z
                  .array(
                    z.object({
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
                  )
                  .min(3)
                  .describe("Array of line segments defining the boundary"),
              })
              .describe("Boundary definition with outer loop"),
            thickness: wireLengthSchema.describe("Thickness (wire unit); for floors without typeId it selects/creates a type of this thickness"),
            structural: z.boolean().optional().describe("Floors: mark as structural (default false)"),
            baseLevel: wireLengthSchema.describe("Base level height (wire unit)"),
            baseOffset: wireLengthSchema.describe("Offset from the base level (wire unit)"),
          })
        )
        .describe("Array of surface-based elements to create"),
    },
    async (args, extra) => {
      const params = args;
      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "create_surface_based_element",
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
              text: `Create surface-based element failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
