import { z } from "zod";
import { idSchema } from "../utils/idInput.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { bulkInputShape } from "../utils/bulkInput.js";
import { runBulkCommand } from "../utils/bulkCommand.js";
import { wirePositiveLengthSchema } from "../utils/lengthInput.js";

const parameterValue = z.union([z.number(), z.string().max(1024), z.boolean()]);

export const familyTypeItemSchema = z
  .object({
    newName: z.string().min(1).max(256).describe("Name of the type to create (or update if it exists)"),
    sourceTypeId: idSchema.optional().describe("Type to duplicate"),
    familyName: z
      .string()
      .min(1)
      .max(256)
      .optional()
      .describe("Loaded family to duplicate a type of, e.g. 'M_WWF-Welded Wide Flange-Column' (see load_family)"),
    typeName: z.string().min(1).max(256).optional().describe("Which type of familyName/category to duplicate (default the first)"),
    category: z
      .string()
      .min(1)
      .max(128)
      .optional()
      .describe("For system types without a family: OST_Floors, OST_Walls, OST_Roofs, OST_Ceilings, OST_StructuralFoundation, ..."),
    parameters: z
      .record(z.string().min(1).max(256), parameterValue)
      .optional()
      .describe(
        "Type parameters to set. Numbers on length parameters use the wire unit (e.g. {d:1000, bf:1000, tw:20, tf:20} for a welded I, {b:600, h:800} for a concrete beam, {Width:4000, Length:5500, 'Foundation Thickness':1500} for a footing); strings use Revit's display format"
      ),
    thickness: wirePositiveLengthSchema()
      .optional()
      .describe("Wall/floor/roof/ceiling types: total thickness (wire unit; the core layer absorbs the change)"),
    ifExists: z
      .enum(["update", "reuse", "error"])
      .optional()
      .describe("When newName already exists: update its parameters (default), reuse it unchanged, or fail"),
    listParameters: z.boolean().optional().describe("Return the type's editable parameters and values"),
    strict: z
      .boolean()
      .optional()
      .describe("Override the call-level strict for this item: false creates the type even when a parameter name is unknown (warning only)"),
  })
  .strict()
  .refine((t) => t.sourceTypeId !== undefined || t.familyName !== undefined || t.category !== undefined, {
    message: "Give sourceTypeId, familyName or category",
  });

export type FamilyTypeItem = z.infer<typeof familyTypeItemSchema>;

export function registerCreateFamilyTypeTool(server: McpServer) {
  server.tool(
    "create_family_type",
    "Create sized types by duplicating an existing family or system type and setting its type parameters - the step every structural model needs before placing elements: welded/rolled steel sections (WWF: d, bf, tw, tf), concrete columns and beams (b, h), footings/pile caps (Width, Length, Foundation Thickness), piles, and floor/wall/roof thickness. " +
      "Model lengths use the wire unit (mm on metric projects, decimal feet on imperial; unit strings like 11'-4\" or 300mm accepted). Re-running with the same newName updates the existing type (idempotent). Each item reports typeId, applied parameters and warnings. strict (default true): an item naming a parameter the type does not have fails before anything is created, and the error lists the type's parameters; strict:false creates the type anyway and only warns. Load the family first with load_family. " +
      "For hundreds of types pass a local dataFile (JSON/JSONL/CSV; in CSV put parameters as JSON text, e.g. a column parameters = {\"b\":300,\"h\":600}, or as dotted headers parameters.b, parameters.h). Sent in chunks of 300, one undo step per chunk.",
    {
      types: z.array(familyTypeItemSchema).min(1).max(500).optional().describe("Types to create or update"),
      strict: z
        .boolean()
        .optional()
        .describe("Default true: fail an item (nothing created) when any of its parameter names is not found on the type. false: create it and warn"),
      ...bulkInputShape,
    },
    async (args) =>
      runBulkCommand<FamilyTypeItem>("create_family_type", args, "types", {
        itemSchema: familyTypeItemSchema,
        base: args.strict === undefined ? undefined : { strict: args.strict },
        jsonFields: ["parameters"],
        stringFields: ["newName", "familyName", "typeName", "category"],
        chunkSize: 300,
      })
  );
}
