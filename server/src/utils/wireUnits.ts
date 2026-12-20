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

const imperialWireUnits: WireUnits = { wireUnit: "ft", imperial: true, lengthUnitTypeId: "", documentId: null };

/**
 * Fallback when get_wire_units is missing (e.g. the add-in's Settings registry predates it) or
 * malformed. The add-in's own handlers still follow the document unit, so guessing mm here would
 * send every length 304.8x too big on a feet document. get_document_info carries a top-level
 * "units": "ft" on feet documents (no key = mm, also on add-ins older than the wire unit).
 */
function fromDocumentInfo(client: WireUnitsClient): Promise<WireUnits> {
  return client
    .sendCommand("get_document_info", {})
    .then((reply) => {
      const raw = (reply ?? {}) as Record<string, any>;
      const body = (raw.Response ?? raw.response ?? raw) as Record<string, unknown>;
      return body && body.units === "ft" ? imperialWireUnits : metricWireUnits;
    })
    .catch(() => metricWireUnits);
}

function parseWireUnits(value: unknown): WireUnits | null {
  if (!value || typeof value !== "object") return null;
  // The add-in replies with a { Success, Message, Response } envelope (either casing).
  const raw = value as Record<string, unknown>;
  const body = raw.Response ?? raw.response;
  const result = (body && typeof body === "object" ? body : value) as Partial<WireUnits>;
  if (result.wireUnit !== "mm" && result.wireUnit !== "ft") return null;
  if (typeof result.imperial !== "boolean" || typeof result.lengthUnitTypeId !== "string") return null;
  if (result.documentId !== null && (typeof result.documentId !== "number" || !Number.isSafeInteger(result.documentId))) {
    return null;
  }
  return {
    wireUnit: result.wireUnit,
    imperial: result.imperial,
    lengthUnitTypeId: result.lengthUnitTypeId,
    documentId: result.documentId,
  };
}

/** Gets the units for this socket connection; without get_wire_units it asks get_document_info, then assumes metric. */
export function getWireUnits(client: WireUnitsClient, now: number = Date.now()): Promise<WireUnits> {
  const cached = unitsByConnection.get(client);
  if (cached && now - cached.at < WIRE_UNITS_TTL_MS) return cached.pending;
  const pending = client
    .sendCommand("get_wire_units", {})
    .then((reply) => parseWireUnits(reply) ?? fromDocumentInfo(client))
    .catch(() => fromDocumentInfo(client));
  unitsByConnection.set(client, { at: now, pending });
  return pending;
}

/** Drops the cached units of a connection (e.g. after a command that switches the active document). */
export function invalidateWireUnits(client: WireUnitsClient): void {
  unitsByConnection.delete(client);
}
