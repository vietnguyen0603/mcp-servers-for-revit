import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema, sendDocumentationCommand } from "../utils/documentationSchemas.js";
import { wireLengthSchema as lengthSchema, wirePoint3LengthSchema as point3LengthSchema, wirePositiveLengthSchema as positiveLengthSchema } from "../utils/lengthInput.js";

const lineStyle = z.string().min(1).max(256);

const lineItemSchema = z.union([
  z
    .object({ start: point3LengthSchema, end: point3LengthSchema, lineStyle: lineStyle.optional() })
    .strict()
    .describe("Straight line"),
  z
    .object({
      center: point3LengthSchema,
      radius: positiveLengthSchema().describe("Radius (mm, or a unit string such as 6\")"),
      startAngleDeg: z.number().finite().optional().default(0),
      endAngleDeg: z.number().finite().optional().default(360),
      lineStyle: lineStyle.optional(),
    })
    .strict()
    .refine((arc) => arc.endAngleDeg > arc.startAngleDeg, { message: "endAngleDeg must exceed startAngleDeg" })
    .describe("Arc; angles are measured counter-clockwise from the view's right direction. 0–360 draws a full circle"),
  z
    .object({
      points: z.array(point3LengthSchema).min(2).max(1000),
      closed: z.boolean().optional().default(false),
      lineStyle: lineStyle.optional(),
      filletRadius: lengthSchema
        .refine((v) => v >= 0, { message: "must not be negative" })
        .optional()
        .describe("Round every corner with a tangent arc of this radius (mm); end points of open polylines stay sharp"),
      filletRadii: z
        .array(lengthSchema.refine((v) => v >= 0, { message: "must not be negative" }))
        .max(1000)
        .optional()
        .describe("Per-vertex fillet radius (mm), one per point (0 = sharp); overrides filletRadius"),
    })
    .strict()
    .refine((poly) => poly.filletRadii === undefined || poly.filletRadii.length === poly.points.length, {
      message: "filletRadii needs one value per point",
      path: ["filletRadii"],
    })
    .describe(
      "Polyline through the points. filletRadius/filletRadii round the corners (e.g. stirrups/ties); a radius that does not fit the adjacent segments is reduced and reported in warnings"
    ),
]);

export function registerCreateDetailLinesTool(server: McpServer) {
  server.tool(
    "create_detail_lines",
    "Create view-specific detail lines, arcs and polylines in a view or on a sheet. Model points and radii use the active wire unit (millimetres for metric projects, feet for imperial projects); sheet and drafting-view coordinates stay millimetres. Strings may carry units such as 2'-9\", 3/4\", 300mm and are projected onto the view plane. lineStyle is the name of a Lines subcategory such as 'Thin Lines'; an item's lineStyle overrides the request default. Not available in 3D views or schedules.",
    {
      viewId: elementIdSchema.optional().describe("View or sheet (default active view)"),
      lineStyle: lineStyle.optional().describe("Default line style for all items"),
      lines: z.array(lineItemSchema).min(1).max(1000),
    },
    async (args) => sendDocumentationCommand("create_detail_lines", args)
  );
}
