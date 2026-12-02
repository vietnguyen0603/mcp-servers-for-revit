import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

export function registerSetFloorOffsetTool(server: McpServer) {
  server.tool(
    "set_floor_offset",
    "Set FLOOR_HEIGHTABOVELEVEL_PARAM for each selected Floor, regenerate the model, and return each floor's id, offsetMm and bboxMm. The offset is in millimetres.",
    {
      floorIds: z.array(elementIdSchema).min(1).max(5000).describe("Floor element ids"),
      heightAboveLevelMm: z.number().finite().describe("Height above the associated level in millimetres"),
    },
    async (args) => sendDocumentationCommand("set_floor_offset", args)
  );
}
