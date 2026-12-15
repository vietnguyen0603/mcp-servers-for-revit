import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

export function registerSetFloorOffsetTool(server: McpServer) {
  server.tool(
    "set_floor_offset",
    "Set FLOOR_HEIGHTABOVELEVEL_PARAM for each selected Floor, regenerate the model, and return each floor's id, offset and bounding box in the active wire unit (millimetres for metric projects, feet for imperial projects).",
    {
      floorIds: z.array(elementIdSchema).min(1).max(5000).describe("Floor element ids"),
      heightAboveLevelMm: z.number().finite().describe("Height above the associated level in the active wire unit"),
    },
    async (args) => sendDocumentationCommand("set_floor_offset", args)
  );
}
