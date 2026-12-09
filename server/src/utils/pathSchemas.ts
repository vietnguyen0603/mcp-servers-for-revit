import { z } from "zod";

const BACKSLASH = 92;

function isAbsoluteWindowsPath(value: string): boolean {
  const hasDrive =
    value.length >= 3 &&
    /^[A-Za-z]:/.test(value) &&
    (value[2] === "/" || value.charCodeAt(2) === BACKSLASH);
  const isUnc = value.charCodeAt(0) === BACKSLASH && value.charCodeAt(1) === BACKSLASH;
  return hasDrive || isUnc;
}

/** Absolute path of a report file written on the Revit machine. */
export const absoluteFilePathSchema = z
  .string()
  .min(3)
  .max(1024)
  .refine(isAbsoluteWindowsPath, {
    message: "path must be an absolute Windows path, e.g. C:/Temp/report.json",
  });
