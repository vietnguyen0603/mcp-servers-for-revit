import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

const pointSchema = z.object({
  x: z.number().finite().describe("X in millimetres"),
  y: z.number().finite().describe("Y in millimetres"),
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
    "List scope boxes as id, name and bboxMm {min,max}; resize a scope box by replacing supplied minMm and/or maxMm coordinates; or delete scope boxes and report deleted versus not-found ids. Resize fails when the scope box has no current bounding box. All coordinates are millimetres.",
    { actions: z.array(actionSchema).min(1).max(100).describe("Actions run in order") },
    async (args) => sendDocumentationCommand("manage_scope_boxes", args)
  );
}
