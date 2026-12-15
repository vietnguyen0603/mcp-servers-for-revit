import { describe, expect, it, vi } from "vitest";
import { getWireUnits } from "../src/utils/wireUnits.js";

describe("getWireUnits", () => {
  it("caches a valid discovery result for one connection", async () => {
    const client = {
      sendCommand: vi.fn().mockResolvedValue({
        wireUnit: "ft",
        imperial: true,
        lengthUnitTypeId: "autodesk.unit.unit:feet-1.0.0",
        documentId: 42,
      }),
    };

    await expect(getWireUnits(client as any)).resolves.toMatchObject({ wireUnit: "ft", documentId: 42 });
    await getWireUnits(client as any);
    expect(client.sendCommand).toHaveBeenCalledTimes(1);
    expect(client.sendCommand).toHaveBeenCalledWith("get_wire_units", {});
  });

  it("uses metric units when discovery fails or returns an invalid contract", async () => {
    const missing = { sendCommand: vi.fn().mockRejectedValue(new Error("method not found")) };
    const invalid = { sendCommand: vi.fn().mockResolvedValue({ wireUnit: "yards" }) };

    await expect(getWireUnits(missing as any)).resolves.toMatchObject({ wireUnit: "mm", imperial: false });
    await expect(getWireUnits(invalid as any)).resolves.toMatchObject({ wireUnit: "mm", imperial: false });
  });
});
