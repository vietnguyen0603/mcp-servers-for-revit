import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wireLengthSchema } from "../utils/lengthInput.js";

const pointSchema = z.object({
  x: wireLengthSchema.describe("X (wire unit)"),
  y: wireLengthSchema.describe("Y (wire unit)"),
}).strict();

const actionSchema = z.discriminatedUnion("action", [
  z.object({ action: z.literal("list") }).strict(),
  z.object({
    action: z.literal("resize"),
    scopeBoxId: elementIdSchema,
    minMm: pointSchema.optional(),
    maxMm: pointSchema.optional(),
  }).strict(),
  z.object({
    action: z.literal("delete"),
    scopeBoxIds: z.array(elementIdSchema).min(1).max(5000),
  }).strict(),
]).superRefine((action, ctx) => {
  if (action.action === "resize" && action.minMm === undefined && action.maxMm === undefined) {
    ctx.addIssue({ code: z.ZodIssueCode.custom, message: "resize requires minMm and/or maxMm" });
  }
});

export function registerManageScopeBoxesTool(server: McpServer) {
  server.tool(
    "manage_scope_boxes",
    "List scope boxes as id, name and bounding box {min,max}; resize a scope box by replacing supplied min/max coordinates; or delete scope boxes and report deleted versus not-found ids. Resize fails when the scope box has no current bounding box. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted).",
    { actions: z.array(actionSchema).min(1).max(100).describe("Actions run in order") },
    async (args) => sendDocumentationCommand("manage_scope_boxes", args)
  );
}
