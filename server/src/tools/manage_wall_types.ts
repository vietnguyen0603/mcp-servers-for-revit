import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wirePositiveLengthSchema } from "../utils/lengthInput.js";

const nameSchema = z.string().min(1).max(256);
const lengthSchema = wirePositiveLengthSchema(100000);

const listActionSchema = z.object({
  action: z.literal("list"),
  nameContains: z.string().max(256).optional().describe("Case-insensitive type-name substring"),
}).strict();

const duplicateActionSchema = z.object({
  action: z.literal("duplicate"),
  sourceTypeId: elementIdSchema.optional(),
  sourceName: nameSchema.optional(),
  newName: nameSchema.describe("Name for the duplicated wall type"),
  widthMm: lengthSchema.optional().describe("Set the Width parameter (wire unit; the Mm name is historical)"),
  depthMm: lengthSchema.optional().describe("Set the Depth parameter when present (wire unit)"),
}).strict();

const modifyActionSchema = z.object({
  action: z.literal("modify"),
  typeId: elementIdSchema.optional(),
  name: nameSchema.optional(),
  widthMm: lengthSchema.optional().describe("Set the Width parameter (wire unit)"),
  depthMm: lengthSchema.optional().describe("Set the Depth parameter when present (wire unit)"),
}).strict();

const createActionSchema = z.object({
  action: z.literal("create"),
  name: nameSchema.describe("Name for the new wall type"),
  widthMm: lengthSchema.describe("Width parameter (wire unit)"),
  depthMm: lengthSchema.optional().describe("Depth parameter when present (wire unit)"),
}).strict();

const actionSchema = z.discriminatedUnion("action", [listActionSchema, duplicateActionSchema, modifyActionSchema, createActionSchema])
  .superRefine((action, ctx) => {
    if (action.action === "duplicate" && (action.sourceTypeId !== undefined) === (action.sourceName !== undefined)) {
      ctx.addIssue({ code: z.ZodIssueCode.custom, message: "duplicate requires exactly one of sourceTypeId or sourceName" });
    }
    if (action.action === "modify" && (action.typeId !== undefined) === (action.name !== undefined)) {
      ctx.addIssue({ code: z.ZodIssueCode.custom, message: "modify requires exactly one of typeId or name" });
    }
  });

export function registerManageWallTypesTool(server: McpServer) {
  server.tool(
    "manage_wall_types",
    "List, duplicate, modify, or create wall types. duplicate requires exactly one sourceTypeId or sourceName; modify requires exactly one typeId or name. create duplicates an available base wall type, then applies its name and width. widthMm sets the Width parameter; depthMm sets the Depth parameter when it exists. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    {
      actions: z.array(actionSchema).min(1).max(100).describe("Actions run in order"),
      limit: z.number().int().min(1).max(5000).optional().describe("Maximum types returned by list actions"),
    },
    async (args) => sendDocumentationCommand("manage_wall_types", args)
  );
}
