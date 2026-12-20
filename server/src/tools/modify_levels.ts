import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wireLengthSchema } from "../utils/lengthInput.js";

const levelEdit = z
  .object({
    levelId: elementIdSchema.optional().describe("Level element id"),
    name: z.string().min(1).max(256).optional().describe("Current level name (when levelId is not given)"),
    newName: z.string().min(1).max(256).optional().describe("New level name"),
    elevation: wireLengthSchema.optional().describe("New elevation from the project base point (wire unit)"),
    isBuildingStory: z.boolean().optional().describe("Set the Building Story flag"),
    structuralPlan: z.boolean().optional().describe("true: create a structural plan view for the level if it has none"),
    floorPlan: z.boolean().optional().describe("true: create a floor plan view for the level if it has none"),
  })
  .strict()
  .refine((l) => l.levelId !== undefined || l.name !== undefined, { message: "Give levelId or name" });

export function registerModifyLevelsTool(server: McpServer) {
  server.tool(
    "modify_levels",
    "Rename levels, move them to a new elevation, set Building Story, and create missing structural or floor plan views - in one undo step. " +
      "Identify each level by levelId or current name. structuralPlan/floorPlan: true only adds a view when the level has none of that kind (false never deletes views). " +
      "Each item reports levelId, name, elevation (wire unit), what changed and the ids of created views. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    {
      levels: z.array(levelEdit).min(1).max(200).describe("Level edits"),
    },
    async (args) => sendDocumentationCommand("modify_levels", args)
  );
}
