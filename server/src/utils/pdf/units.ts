/** pdf_extract works in mm internally; these convert its model-space inputs/outputs to the wire unit. */
import type { ExtractRequest } from "./extract.js";

export type PdfUnits = "mm" | "ft";

const MM_PER_FT = 304.8;

/** Result keys holding model lengths (everything else is a count, angle, label, PDF points or a unit-named field). */
const LENGTH_KEYS = new Set([
  "x", "y", "b", "h", "W", "H", "thickness", "length", "width", "value",
  "minX", "minY", "maxX", "maxY", "expected", "fitted", "error",
]);
/** Subtrees that are not model lengths. */
const SKIP_KEYS = new Set(["pageSize", "calibration", "schedule", "grayHistogram", "warnings", "unsizedLabels"]);

const toFt = (mm: number) => Math.round((mm / MM_PER_FT) * 1e5) / 1e5;

/** Model coords given in `units` -> mm (calibration model points / grid values, box). */
export function requestToMm(req: ExtractRequest, units: PdfUnits): ExtractRequest {
  if (units === "mm") return req;
  const k = MM_PER_FT;
  const out: ExtractRequest = { ...req };
  const c = req.calibration;
  if (c && "grids" in c) {
    const scaleMap = (m?: Record<string, number>) => (m ? Object.fromEntries(Object.entries(m).map(([l, v]) => [l, v * k])) : undefined);
    out.calibration = { grids: { x: scaleMap(c.grids.x), y: scaleMap(c.grids.y) } };
  } else if (c) {
    const pt = (p: { pdf: { x: number; y: number }; model: { x: number; y: number } }) => ({ pdf: p.pdf, model: { x: p.model.x * k, y: p.model.y * k } });
    out.calibration = { pointA: pt(c.pointA), pointB: pt(c.pointB) };
  }
  if (req.box) out.box = { minX: req.box.minX * k, minY: req.box.minY * k, maxX: req.box.maxX * k, maxY: req.box.maxY * k };
  return out;
}

function scaleTree(v: unknown): unknown {
  if (Array.isArray(v)) return v.map(scaleTree);
  if (!v || typeof v !== "object") return v;
  const out: Record<string, unknown> = {};
  for (const [key, val] of Object.entries(v)) {
    if (SKIP_KEYS.has(key)) out[key] = val;
    else if (typeof val === "number" && LENGTH_KEYS.has(key)) out[key] = toFt(val);
    else out[key] = scaleTree(val);
  }
  return out;
}

/**
 * mm result -> `units`. Uncalibrated results (PDF points) are left alone.
 * Unit-named fields (areaM2, sizeMm, resolutionMm, mmPerPoint) keep their unit.
 */
export function resultToUnits(result: Record<string, unknown>, units: PdfUnits): Record<string, unknown> {
  const cal = result.calibration as Record<string, any> | undefined;
  if (!cal || cal.units !== "mm") return result;
  if (units === "mm") return result;
  const out = scaleTree(result) as Record<string, unknown>;
  const t = cal.transform as Record<string, number> | undefined;
  out.calibration = {
    ...cal,
    units: "ft",
    ...(typeof cal.mmPerPoint === "number" ? { ftPerPoint: Math.round((cal.mmPerPoint / MM_PER_FT) * 1e8) / 1e8 } : {}),
    ...(t ? { transform: Object.fromEntries(Object.entries(t).map(([key, n]) => [key, Math.round((n / MM_PER_FT) * 1e9) / 1e9])) } : {}),
    ...(Array.isArray(cal.residuals) ? { residuals: scaleTree(cal.residuals) } : {}),
  };
  return out;
}
