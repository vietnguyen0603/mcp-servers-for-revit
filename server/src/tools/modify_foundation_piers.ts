import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wirePositiveLengthSchema } from "../utils/lengthInput.js";

const nameSchema = z.string().min(1).max(256);

const filterSchema = z.object({
  familyName: nameSchema.optional(),
  typeName: nameSchema.optional(),
  mark: z.string().min(1).max(256).optional(),
  levelName: nameSchema.optional(),
}).strict().refine(
  (filter) => Object.values(filter).some((value) => value !== undefined),
  { message: "Give at least one filter criterion" }
);

const setSchema = z.object({
  typeId: elementIdSchema.optional(),
  familyName: nameSchema.optional(),
  typeName: nameSchema.optional(),
  lengthMm: wirePositiveLengthSchema(100000).optional().describe("Pier length (wire unit; the Mm name is historical)"),
  lengthParameter: nameSchema.optional().describe("Length parameter name"),
}).strict().refine(
  (changes) => Object.values(changes).some((value) => value !== undefined),
  { message: "Give at least one change" }
);

export function registerModifyFoundationPiersTool(server: McpServer) {
  server.tool(
    "modify_foundation_piers",
    "Modify structural foundation pier instances matching familyName, typeName, mark, and/or levelName. Set their type by typeId or familyName/typeName, and optionally set their lengthMm through lengthParameter. dryRun reports matches without changing them. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    {
      filter: filterSchema.describe("Every supplied criterion must match"),
      set: setSchema.describe("Changes to apply to each matching pier"),
      dryRun: z.boolean().default(false).describe("Report matches without modifying them"),
    },
    async (args) => sendDocumentationCommand("modify_foundation_piers", args)
  );
}
