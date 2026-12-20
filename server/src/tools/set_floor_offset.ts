import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wireLengthSchema } from "../utils/lengthInput.js";

export function registerSetFloorOffsetTool(server: McpServer) {
  server.tool(
    "set_floor_offset",
    "Set FLOOR_HEIGHTABOVELEVEL_PARAM for each selected Floor, regenerate the model, and return each floor's id, offset and bounding box in the wire unit. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    {
      floorIds: z.array(elementIdSchema).min(1).max(5000).describe("Floor element ids"),
      heightAboveLevelMm: wireLengthSchema.describe("Height above the associated level (wire unit; the Mm name is historical)"),
    },
    async (args) => sendDocumentationCommand("set_floor_offset", args)
  );
}
