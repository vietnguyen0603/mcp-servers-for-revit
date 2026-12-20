import { z } from "zod";
import { wirePoint2LengthSchema } from "./lengthInput.js";
import { idSchema } from "./idInput.js";

/** Shared input pieces for create_slabs and create_foundations (model lengths use the wire unit). */

export const levelRefSchema = z
  .union([z.string().min(1).max(256), z.number().finite()])
  .describe(
    "Level: name (string), level element id, or elevation in the wire unit (a number that is not a level id; when no level is within tolerance the nearest level is used and the difference is added to the offset)"
  );

export const polygonSchema = z
  .array(wirePoint2LengthSchema)
  .min(3)
  .max(2000)
  .describe("Closed polygon as {x,y} points in the wire unit (do not repeat the first point)");

export const segmentSchema = z
  .object({
    start: wirePoint2LengthSchema,
    end: wirePoint2LengthSchema,
    mid: wirePoint2LengthSchema.optional().describe("A point on the arc between start and end; omit for a straight segment"),
  })
  .strict();

export const markSchema = z.union([z.string().max(256), z.number().finite()]).describe("Mark parameter value");

export const typeIdSchema = idSchema;
