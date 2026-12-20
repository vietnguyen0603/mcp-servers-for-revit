/** Anything that can send a command: a RevitClientConnection or a test double. */
export interface WireUnitsClient {
  sendCommand(command: string, params: unknown): Promise<unknown>;
}

export type WireUnit = "mm" | "ft";

export interface WireUnits {
  wireUnit: WireUnit;
  imperial: boolean;
  lengthUnitTypeId: string;
  documentId: number | null;
}

const metricWireUnits: WireUnits = {
  wireUnit: "mm",
  imperial: false,
  lengthUnitTypeId: "",
  documentId: null,
};

/**
 * Connections are opened per tool call, so a per-connection entry normally
 * lives for one call. The TTL bounds a long-lived connection (e.g. a large
 * draw_detail) so a metric <-> imperial document switch is picked up.
 */
export const WIRE_UNITS_TTL_MS = 30_000;

const unitsByConnection = new WeakMap<WireUnitsClient, { at: number; pending: Promise<WireUnits> }>();

function normalizeWireUnits(value: unknown): WireUnits {
  if (!value || typeof value !== "object") return metricWireUnits;
  // The add-in replies with a { Success, Message, Response } envelope (either casing).
  const raw = value as Record<string, unknown>;
  const body = raw.Response ?? raw.response;
  const result = (body && typeof body === "object" ? body : value) as Partial<WireUnits>;
  if (result.wireUnit !== "mm" && result.wireUnit !== "ft") return metricWireUnits;
  if (typeof result.imperial !== "boolean" || typeof result.lengthUnitTypeId !== "string") return metricWireUnits;
  if (result.documentId !== null && (typeof result.documentId !== "number" || !Number.isSafeInteger(result.documentId))) {
    return metricWireUnits;
  }
  return {
    wireUnit: result.wireUnit,
    imperial: result.imperial,
    lengthUnitTypeId: result.lengthUnitTypeId,
    documentId: result.documentId,
  };
}

/** Gets the units for this socket connection; failed or older command sets stay metric. */
export function getWireUnits(client: WireUnitsClient, now: number = Date.now()): Promise<WireUnits> {
  const cached = unitsByConnection.get(client);
  if (cached && now - cached.at < WIRE_UNITS_TTL_MS) return cached.pending;
  const pending = client.sendCommand("get_wire_units", {}).then(normalizeWireUnits).catch(() => metricWireUnits);
  unitsByConnection.set(client, { at: now, pending });
  return pending;
}

/** Drops the cached units of a connection (e.g. after a command that switches the active document). */
export function invalidateWireUnits(client: WireUnitsClient): void {
  unitsByConnection.delete(client);
}
