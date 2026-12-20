import { z } from "zod";

/**
 * Agents often send ids as strings ("123"). Digit-only strings become numbers
 * before validation; anything else (e.g. "12a", "1.5", "") fails as before.
 */
export function coerceDigits(value: unknown): unknown {
  if (typeof value !== "string") return value;
  const text = value.trim();
  return /^\d+$/.test(text) ? Number(text) : value;
}

/** Like coerceDigits, but also accepts a leading minus sign (signed integer ids). */
export function coerceSignedDigits(value: unknown): unknown {
  if (typeof value !== "string") return value;
  const text = value.trim();
  return /^-?\d+$/.test(text) ? Number(text) : value;
}

/** Numeric strings ("12.5", "-3") become numbers before validation. */
export function coerceNumericString(value: unknown): unknown {
  if (typeof value !== "string") return value;
  const text = value.trim();
  return /^-?(?:\d+(?:\.\d+)?|\.\d+)$/.test(text) ? Number(text) : value;
}

/**
 * Preprocess with the input type of the inner schema, so schemas built from it
 * keep their declared input types (callers type them as ZodType<T>); at run
 * time the coercion still accepts the strings.
 */
function coerced(coerce: (value: unknown) => unknown, schema: z.ZodNumber): z.ZodEffects<z.ZodNumber, number, number> {
  return z.preprocess(coerce, schema) as unknown as z.ZodEffects<z.ZodNumber, number, number>;
}

/** Positive integer element id; digit-only strings are accepted. */
export const idSchema = coerced(coerceDigits, z.number().int().positive());

/** Integer id that may be negative (built-in categories, -1 = none); digit strings are accepted. */
export const signedIdSchema = coerced(coerceSignedDigits, z.number().int());

/** A finite number; plain numeric strings are accepted. */
export const finiteNumberSchema = coerced(coerceNumericString, z.number().finite());
