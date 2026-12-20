import { describe, expect, it, vi } from "vitest";
import { getWireUnits, invalidateWireUnits, WIRE_UNITS_TTL_MS } from "../src/utils/wireUnits.js";
import { RevitClientConnection } from "../src/utils/SocketClient.js";
import { wireLengthSchema } from "../src/utils/lengthInput.js";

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

  it("unwraps the add-in's { Success, Message, Response } envelope", async () => {
    const client = {
      sendCommand: vi.fn().mockResolvedValue({
        Success: true,
        Message: "Wire units resolved.",
        Response: { wireUnit: "ft", imperial: true, lengthUnitTypeId: "autodesk.unit.unit:feetFractionalInches-1.0.0", documentId: 7 },
      }),
    };
    await expect(getWireUnits(client as any)).resolves.toMatchObject({ wireUnit: "ft", imperial: true });
  });

  it("falls back to get_document_info units when get_wire_units is not registered", async () => {
    const client = {
      sendCommand: vi.fn(async (command: string) => {
        if (command === "get_wire_units") throw new Error("Method 'get_wire_units' not found");
        return { Success: true, Message: "Document.", Response: { title: "Lot 5", units: "ft" } };
      }),
    };
    await expect(getWireUnits(client as any)).resolves.toMatchObject({ wireUnit: "ft", imperial: true });
    expect(client.sendCommand).toHaveBeenCalledWith("get_document_info", {});
  });

  it("uses metric units when discovery fails or returns an invalid contract", async () => {
    const missing = { sendCommand: vi.fn().mockRejectedValue(new Error("method not found")) };
    const invalid = { sendCommand: vi.fn().mockResolvedValue({ wireUnit: "yards" }) };

    await expect(getWireUnits(missing as any)).resolves.toMatchObject({ wireUnit: "mm", imperial: false });
    await expect(getWireUnits(invalid as any)).resolves.toMatchObject({ wireUnit: "mm", imperial: false });
  });

  it("re-discovers after the TTL or an explicit invalidation (document switch)", async () => {
    const client = {
      sendCommand: vi
        .fn()
        .mockResolvedValueOnce({ wireUnit: "ft", imperial: true, lengthUnitTypeId: "ft", documentId: 1 })
        .mockResolvedValueOnce({ wireUnit: "mm", imperial: false, lengthUnitTypeId: "mm", documentId: 2 })
        .mockResolvedValueOnce({ wireUnit: "ft", imperial: true, lengthUnitTypeId: "ft", documentId: 1 }),
    };
    const t0 = 1_000_000;
    await expect(getWireUnits(client, t0)).resolves.toMatchObject({ wireUnit: "ft" });
    await expect(getWireUnits(client, t0 + WIRE_UNITS_TTL_MS - 1)).resolves.toMatchObject({ wireUnit: "ft" });
    await expect(getWireUnits(client, t0 + WIRE_UNITS_TTL_MS)).resolves.toMatchObject({ wireUnit: "mm", documentId: 2 });
    invalidateWireUnits(client);
    await expect(getWireUnits(client, t0 + WIRE_UNITS_TTL_MS + 1)).resolves.toMatchObject({ wireUnit: "ft" });
    expect(client.sendCommand).toHaveBeenCalledTimes(3);
  });
});

describe("RevitClientConnection.sendCommand", () => {
  it("resolves unit strings to the wire unit for every command, with one discovery per connection", async () => {
    const connection = new RevitClientConnection("127.0.0.1", 1);
    const raw = vi.spyOn(connection as any, "sendRaw").mockImplementation(async (command: unknown) =>
      command === "get_wire_units" ? { wireUnit: "ft", imperial: true, lengthUnitTypeId: "ft", documentId: 3 } : { ok: true }
    );
    await connection.sendCommand("create_walls", { walls: [{ height: wireLengthSchema.parse("11'-4\""), offset: 2 }] });
    await connection.sendCommand("create_walls", { walls: [{ height: wireLengthSchema.parse("300mm") }] });
    await connection.sendCommand("list_views", { limit: 5 });
    expect(raw.mock.calls.map((call) => call[0])).toEqual(["get_wire_units", "create_walls", "create_walls", "list_views"]);
    const wall = (raw.mock.calls[1][1] as any).walls[0];
    expect(typeof wall.height).toBe("number");
    expect(wall.height).toBeCloseTo(11 + 4 / 12, 9);
    expect(wall.offset).toBe(2);
    expect((raw.mock.calls[2][1] as any).walls[0].height).toBeCloseTo(300 / 304.8, 9);
    connection.socket.destroy();
  });
});
