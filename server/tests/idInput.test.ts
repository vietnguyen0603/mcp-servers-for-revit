import { describe, expect, it } from "vitest";
import { z } from "zod";
import { finiteNumberSchema, idSchema, signedIdSchema } from "../src/utils/idInput.js";
import { elementIdSchema, point2Schema } from "../src/utils/documentationSchemas.js";
import { typeIdSchema } from "../src/utils/foundationSchemas.js";
import { modelElementIdsSchema } from "../src/utils/modelQaSchemas.js";

describe("id coercion", () => {
  it("accepts digit-only strings as positive ids", () => {
    expect(idSchema.parse("123")).toBe(123);
    expect(idSchema.parse(" 42 ")).toBe(42);
    expect(elementIdSchema.parse(7)).toBe(7);
    expect(typeIdSchema.parse("9")).toBe(9);
    expect(modelElementIdsSchema.parse(["1", 2])).toEqual([1, 2]);
    expect(z.object({ viewId: elementIdSchema.optional() }).parse({ viewId: "5" })).toEqual({ viewId: 5 });
  });

  it("rejects anything that is not strictly digits", () => {
    for (const bad of ["12a", "1.5", "", "-3", "0x10", "1e3", "abc"]) {
      expect(idSchema.safeParse(bad).success, bad).toBe(false);
    }
    expect(idSchema.safeParse(0).success).toBe(false);
    expect(idSchema.safeParse(1.5).success).toBe(false);
  });

  it("allows signed integer ids where the schema did", () => {
    expect(signedIdSchema.parse("-2000011")).toBe(-2000011);
    expect(signedIdSchema.parse("15")).toBe(15);
    expect(signedIdSchema.safeParse("1.5").success).toBe(false);
  });

  it("accepts plain numeric strings for point coordinates", () => {
    expect(finiteNumberSchema.parse("-12.5")).toBe(-12.5);
    expect(point2Schema.parse({ x: "100", y: 2 })).toEqual({ x: 100, y: 2 });
    expect(point2Schema.safeParse({ x: "2'-0\"", y: 0 }).success).toBe(false);
  });
});
