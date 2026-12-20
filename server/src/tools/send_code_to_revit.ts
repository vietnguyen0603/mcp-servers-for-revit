import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { absoluteFilePathSchema } from "../utils/pathSchemas.js";

const transactionModeSchema = z
  .enum(["auto", "none"])
  .default("auto")
  .describe(
    "How the snippet should interact with Revit transactions. Use 'auto' to wrap the snippet in a transaction, or 'none' when the called code manages its own transactions."
  );

export const sendCodeToRevitShape = {
  code: z
    .string()
    .describe(
      "C# method body run as `static object Execute(Document document, object[] parameters)`: the document variable is `document` (not doc/Document); usings System, System.Linq, System.Collections.Generic, Autodesk.Revit.DB, Autodesk.Revit.UI; return a value."
    ),
  parameters: z
    .array(z.string())
    .optional()
    .describe(
      "Optional execution parameters that will be passed to your code"
    ),
  transactionMode: transactionModeSchema,
  failurePolicy: z
    .enum(["safe", "raw"])
    .default("safe")
    .describe("safe prevents transaction warnings from blocking Revit; raw leaves failure handling to the snippet"),
  dryRun: z
    .boolean()
    .default(false)
    .describe("With transactionMode auto, execute in a transaction and roll back the changes"),
  outFile: absoluteFilePathSchema.optional().describe("Absolute path on the Revit machine for the full result output"),
};

export function registerSendCodeToRevitTool(server: McpServer) {
  server.tool(
    "send_code_to_revit",
    "Send C# code to Revit for execution. The code is the body of `static object Execute(Document document, object[] parameters)`; use `document`. The Revit API always uses internal decimal feet regardless of document units: convert with UnitUtils.ConvertToInternalUnits(value, UnitTypeId.Millimeters) (or UnitTypeId.Inches) and back with UnitUtils.ConvertFromInternalUnits (Revit 2020: DisplayUnitType.DUT_MILLIMETERS). failurePolicy safe (default) swallows transaction warnings so a modal dialog cannot stall the server; dryRun rolls the auto transaction back; outFile writes the full result to a file on the Revit machine.",
    sendCodeToRevitShape,
    async (args, extra) => {
      if (process.env.REVIT_MCP_ALLOW_RAW_CODE !== "1") {
        return {
          content: [
            {
              type: "text",
              text: 'Raw C# execution is disabled. Use granular tools instead: "create_slabs", "create_grids", "set_crop_region", "create_grid_dimensions", "modify_levels", "list_views", "manage_wall_types", "manage_scope_boxes", "cleanup_drafting_views", "get_dimension_details", "set_floor_offset", or "modify_foundation_piers". Set REVIT_MCP_ALLOW_RAW_CODE=1 to explicitly enable this escape hatch.',
            },
          ],
          isError: true,
        };
      }

      const params = {
        code: args.code,
        parameters: args.parameters || [],
        transactionMode: args.transactionMode,
        failurePolicy: args.failurePolicy,
        dryRun: args.dryRun,
        outFile: args.outFile,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("send_code_to_revit", params);
        });

        return {
          content: [
            {
              type: "text",
              text: `Code execution successful!\nResult: ${JSON.stringify(
                response,
                null,
                2
              )}`,
            },
          ],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Code execution failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
