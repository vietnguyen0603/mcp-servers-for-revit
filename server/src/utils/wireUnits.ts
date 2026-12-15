import type { RevitClientConnection } from "./SocketClient.js";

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

const unitsByConnection = new WeakMap<RevitClientConnection, Promise<WireUnits>>();

function normalizeWireUnits(value: unknown): WireUnits {
  if (!value || typeof value !== "object") return metricWireUnits;
  const result = value as Partial<WireUnits>;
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
export function getWireUnits(client: RevitClientConnection): Promise<WireUnits> {
  let pending = unitsByConnection.get(client);
  if (!pending) {
    pending = client.sendCommand("get_wire_units", {}).then(normalizeWireUnits).catch(() => metricWireUnits);
    unitsByConnection.set(client, pending);
  }
  return pending;
}
