import { describe, it, expect } from "vitest";
import { requestToMm, resultToUnits } from "../src/utils/pdf/units.js";
import type { ExtractRequest } from "../src/utils/pdf/extract.js";

describe("pdf_extract units", () => {
  const base: ExtractRequest = { path: "C:/a.pdf", page: 1, extract: ["grids"] };

  it("converts ft calibration points, grid values and box to mm", () => {
    const pts = requestToMm(
      { ...base, calibration: { pointA: { pdf: { x: 1, y: 2 }, model: { x: 10, y: 0 } }, pointB: { pdf: { x: 3, y: 4 }, model: { x: 0, y: 5 } } }, box: { minX: 0, minY: 0, maxX: 1, maxY: 2 } },
      "ft"
    );
    expect(pts.calibration).toEqual({ pointA: { pdf: { x: 1, y: 2 }, model: { x: 3048, y: 0 } }, pointB: { pdf: { x: 3, y: 4 }, model: { x: 0, y: 1524 } } });
    expect(pts.box).toEqual({ minX: 0, minY: 0, maxX: 304.8, maxY: 609.6 });
    const grids = requestToMm({ ...base, calibration: { grids: { x: { A: 0, B: 20 } } } }, "ft");
    expect(grids.calibration).toEqual({ grids: { x: { A: 0, B: 6096 }, y: undefined } });
    expect(requestToMm(base, "mm")).toBe(base);
  });

  it("converts model lengths in the result to ft and keeps PDF points / unit-named fields", () => {
    const result = {
      pageSize: { width: 2592, height: 1728 },
      calibration: { method: "points", units: "mm", mmPerPoint: 304.8, transform: { a: 304.8, b: 0, c: 0, d: -304.8, e: 3048, f: 0 } },
      box: { minX: 0, minY: 0, maxX: 6096, maxY: 3048, source: "input" },
      grids: [{ label: "A", angleDeg: 90, start: { x: 0, y: 0 }, end: { x: 0, y: 3048 }, value: 0 }],
      text: [{ text: "C1", x: 304.8, y: 609.6, angleDeg: 0, sizeMm: 250 }],
      cuts: { fillGray: 0.5, columns: [{ x: 304.8, y: 0, b: 304.8, h: 609.6, rotationDeg: 0, mark: "C1" }], walls: [{ start: { x: 0, y: 0 }, end: { x: 3048, y: 0 }, thickness: 203.2 }], warnings: ["w"] },
      slabOutline: { outline: [{ x: 0, y: 0 }], areaM2: 12.5, resolutionMm: 10, warnings: [] },
      rects: { rects: [{ x: 0, y: 0, length: 914.4, width: 609.6, size: "2800x1200" }] },
    };
    const r = resultToUnits(result, "ft") as any;
    expect(r.pageSize).toEqual({ width: 2592, height: 1728 });
    expect(r.calibration).toMatchObject({ units: "ft", mmPerPoint: 304.8, ftPerPoint: 1, transform: { a: 1, d: -1, e: 10, f: 0 } });
    expect(r.box).toEqual({ minX: 0, minY: 0, maxX: 20, maxY: 10, source: "input" });
    expect(r.grids[0]).toMatchObject({ angleDeg: 90, end: { x: 0, y: 10 }, value: 0 });
    expect(r.text[0]).toMatchObject({ x: 1, y: 2, sizeMm: 250 });
    expect(r.cuts.columns[0]).toMatchObject({ x: 1, b: 1, h: 2, rotationDeg: 0 });
    expect(r.cuts.walls[0].thickness).toBeCloseTo(0.66667, 5);
    expect(r.slabOutline).toMatchObject({ areaM2: 12.5, resolutionMm: 10 });
    expect(r.rects.rects[0]).toMatchObject({ length: 3, width: 2, size: "2800x1200" });
  });

  it("leaves mm and uncalibrated (PDF point) results untouched", () => {
    const mm = { calibration: { units: "mm" }, box: { minX: 5 } };
    expect(resultToUnits(mm, "mm")).toBe(mm);
    const pt = { calibration: { units: "pt" }, text: [{ x: 5, y: 6 }] };
    expect(resultToUnits(pt, "ft")).toBe(pt);
  });
});
