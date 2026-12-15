import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";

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
      x: z.number().finite().describe("Model X coordinate in the active wire unit"),
      y: z.number().finite().describe("Model Y coordinate in the active wire unit"),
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
    "Link or import a PDF file into a Revit view (image underlay) with page/placement options. Requires the Revit PDF import add-in; reads the page, places it at the given location in the active wire unit (millimetres for metric projects, feet for imperial projects) with the chosen placement point. Returns the imageTypeId, imageInstanceId, viewId, page, mode, width/height in the active wire unit.",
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
