import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

const scope = z.union([z.literal("whole"), z.object({ viewId: elementIdSchema }).strict()]);
export const exportIfcShape = {
  mode: z.enum(["export", "link"]), path: z.string().min(1).max(1024).optional(), scope, schema: z.enum(["IFC2X3", "IFC4", "IFC4X3"]).optional(), units: z.enum(["millimeters", "meters"]).optional(),
  placeFromLink: z.object({ origin: z.enum(["auto", "shared", "project"]), level: z.union([z.string().min(1).max(1024), z.number().finite()]).optional() }).optional(),
};
export const exportIfcSchema = z.object(exportIfcShape).superRefine((value, ctx) => {
  if (!value.path) ctx.addIssue({ code: z.ZodIssueCode.custom, path: ["path"], message: `${value.mode} mode requires path` });
});
export type ExportIfcArgs = z.infer<typeof exportIfcSchema>;

export function registerExportIfcTool(server: McpServer) {
  server.tool("export_ifc", "Export IFC files in v1. Paths are local file paths; model coordinates and level placement use the active wire unit (millimetres for metric projects, feet for imperial projects). IFC link mode is deferred; when available, it requires Revit 2024 or newer.", exportIfcShape, async (args) => {
    if (args.mode === "export" && !args.path) return { content: [{ type: "text" as const, text: "export_ifc: export mode requires path." }], isError: true };
    if (args.mode === "link" && !args.path) return { content: [{ type: "text" as const, text: "export_ifc: link mode requires path." }], isError: true };
    return sendDocumentationCommand("export_ifc", args, 1800000);
  });
}
