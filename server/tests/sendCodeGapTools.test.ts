import { describe, expect, it } from "vitest";
import { queryElementsSchema } from "../src/tools/query_elements.js";
import { exportElementDataSchema } from "../src/tools/export_element_data.js";
import { getRebarDataSchema } from "../src/tools/get_rebar_data.js";
import { splitElementSchema } from "../src/tools/split_element.js";
import { transformElementsSchema } from "../src/tools/transform_elements.js";
import { modifyViewsSchema } from "../src/tools/modify_views.js";
import { exportIfcSchema } from "../src/tools/export_ifc.js";

const target = { elementIds: [1] };

describe("send-code gap tool schemas", () => {
  it("applies query and export defaults", () => {
    expect(queryElementsSchema.parse({})).toMatchObject({ limit: 2000, offset: 0 });
    expect(exportElementDataSchema.parse({ path: "C:/elements.csv" })).toMatchObject({
      limit: 2000,
      delimiter: ";",
      inlineMax: 50,
      overwrite: false,
    });
  });

  it("applies write-tool dryRun defaults", () => {
    expect(splitElementSchema.parse({ targets: target, mode: "support" }).dryRun).toBe(true);
    expect(transformElementsSchema.parse({ targets: target, action: "move", delta: { x: 1, y: 2, z: 3 } }).dryRun).toBe(true);
    expect(modifyViewsSchema.parse({ scheduleAudit: true }).dryRun).toBe(true);
  });

  it("rejects missing required fields and invalid enums", () => {
    expect(() => exportElementDataSchema.parse({})).toThrow();
    expect(() => splitElementSchema.parse({ mode: "fraction", fraction: 0.5 })).toThrow();
    expect(() => transformElementsSchema.parse({ targets: target, action: "move" })).toThrow();
    expect(modifyViewsSchema.parse({ views: { ids: [1] } }).dryRun).toBe(true);
    expect(() => exportIfcSchema.parse({ mode: "export", scope: "whole" })).toThrow();
    expect(() => queryElementsSchema.parse({ groupBy: "invalid" })).toThrow();
    expect(() => splitElementSchema.parse({ targets: target, mode: "invalid" })).toThrow();
    expect(() => transformElementsSchema.parse({ targets: target, action: "invalid" })).toThrow();
    expect(() => exportIfcSchema.parse({ mode: "invalid", path: "C:/model.ifc", scope: "whole" })).toThrow();
  });

  it("accepts rebar defaults and rejects invalid projections", () => {
    expect(getRebarDataSchema.parse({})).toMatchObject({ verify: false });
    expect(() => getRebarDataSchema.parse({ projection: ["" ] })).toThrow();
  });

  it("enforces query element and paging caps", () => {
    expect(() => queryElementsSchema.parse({ limit: 20001 })).toThrow();
    expect(() => queryElementsSchema.parse({ elementIds: Array.from({ length: 100001 }, (_, i) => i + 1) })).toThrow();
    expect(() => queryElementsSchema.parse({ elementIds: [] })).toThrow();
    expect(() => queryElementsSchema.parse({ filters: Array.from({ length: 65 }, () => ({ parameter: "Mark", op: "equals" as const, value: "A" })) })).toThrow();
    expect(() => queryElementsSchema.parse({ projection: Array.from({ length: 65 }, () => "Mark") })).toThrow();
  });

  it("limits IFC scope to whole-document or a view", () => {
    expect(exportIfcSchema.parse({ mode: "export", path: "C:/model.ifc", scope: { viewId: 1 } }).scope).toEqual({ viewId: 1 });
    expect(() => exportIfcSchema.parse({ mode: "export", path: "C:/model.ifc", scope: { categories: ["Walls"] } })).toThrow();
    expect(() => exportIfcSchema.parse({ mode: "export", path: "C:/model.ifc", scope: { viewId: 1, elementIds: [2] } })).toThrow();
  });

  it("enforces the 64-key view parameter bound", () => {
    const values: Record<string, string> = {};
    for (let index = 0; index < 65; index += 1) values[`parameter${index}`] = "value";

    expect(() => modifyViewsSchema.parse({
      setParameters: [{ viewId: 1, values }],
    })).toThrow(/64/);
  });
});
