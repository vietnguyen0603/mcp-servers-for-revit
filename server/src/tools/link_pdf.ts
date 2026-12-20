import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wireLengthSchema } from "../utils/lengthInput.js";

export const linkPdfShape = {
  path: z
    .string()
    .min(1)
    .max(400)
    .regex(/^([A-Za-z]:[\\/]|\\\\[^\\]+\\[^\\]+|\/)/, "must be an absolute path")
    .regex(/\.pdf$/i, "must be a .pdf file")
    .describe("Absolute path of the PDF file (as seen by the Revit machine)"),
  mode: z.enum(["link", "import"]).optional().default("link"),
  viewId: elementIdSchema.optional(),
  page: z.number().int().min(1).max(10000).optional().default(1),
  location: z
    .object({
      x: wireLengthSchema.describe("Model X coordinate (wire unit)"),
      y: wireLengthSchema.describe("Model Y coordinate (wire unit)"),
    })
    .strict()
    .optional(),
  placementPoint: z.enum(["topLeft", "center", "topRight", "bottomLeft", "bottomRight"]).optional().default("center"),
};

const linkPdfSchema = z.object(linkPdfShape);
export type LinkPdfArgs = z.infer<typeof linkPdfSchema>;

export function linkPdfProblem(_args: LinkPdfArgs): string | null {
  return null;
}

export function registerLinkPdfTool(server: McpServer) {
  server.tool(
    "link_pdf",
    "Link or import a PDF file into a Revit view (image underlay) with page/placement options. Requires the Revit PDF import add-in; reads the page, places it at the given location with the chosen placement point. Returns the imageTypeId, imageInstanceId, viewId, page, mode, width/height. Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted for location).",
    linkPdfShape,
    async (args) => {
      const problem = linkPdfProblem(args);
      if (problem) {
        return {
          content: [{ type: "text" as const, text: `link_pdf failed: ${problem}` }],
          isError: true,
        };
      }
      return sendDocumentationCommand("link_pdf", args, 180000);
    }
  );
}
