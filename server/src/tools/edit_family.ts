import { z } from "zod";
import { idSchema } from "../utils/idInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { sendDocumentationCommand } from "../utils/documentationSchemas.js";

const targetSchema = z
  .object({
    familyNameOrId: z
      .union([z.string().min(1).max(1024), z.number().int().positive()])
      .optional()
      .describe("Family name or family element id"),
    instanceElementId: idSchema
      .optional()
      .describe("Element id of an instance whose symbol identifies the family to edit"),
  })
  .refine((target) => target.familyNameOrId !== undefined || target.instanceElementId !== undefined, {
    message: "Provide familyNameOrId or instanceElementId",
  });

export const editFamilyShape = {
  target: targetSchema.describe("The family to edit (familyNameOrId or instanceElementId is required)"),
  edits: z
    .array(
      z.object({
        parameter: z.string().min(1).max(1024).describe("Parameter name"),
        kind: z.enum(["formula", "set"]).describe("formula sets a family formula; set writes a parameter value"),
        value: z
          .union([z.string(), z.number().finite(), z.boolean()])
          .describe("Formula expression (string) or parameter value"),
      })
    )
    .min(1)
    .optional()
    .describe("Parameter edits to apply (required unless only saveAs is given)"),
  saveAs: z
    .object({
      path: z.string().min(1).max(1024).optional().describe("Target .rfa path on the Revit machine"),
      name: z.string().min(1).max(1024).optional().describe("Target family file name"),
    })
    .optional()
    .describe("Save the edited family to a new file"),
  reloadInto: z
    .object({
      document: z.string().min(1).max(1024).optional().describe("Title of the host document (default: the current document)"),
    })
    .optional()
    .describe("Reload the edited family into an open document"),
  dryRun: z.boolean().default(true).describe("Report the planned edits without applying them"),
};

export function registerEditFamilyTool(server: McpServer) {
  server.tool(
    "edit_family",
    "Edit family parameter formulas or values, optionally save the family and reload it into an open document. Defaults to a dry run; set dryRun:false only after reviewing the planned edits.",
    editFamilyShape,
    async (args) => {
      if (!args.edits && !args.saveAs) {
        return { content: [{ type: "text" as const, text: "edit_family: provide edits or saveAs." }], isError: true };
      }
      return sendDocumentationCommand("edit_family", args, 600000);
    }
  );
}
