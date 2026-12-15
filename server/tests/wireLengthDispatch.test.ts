import { beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("../src/utils/ConnectionManager.js", async () => await import("./helpers/connectionMock.js"));

import { sendDocumentationCommand } from "../src/utils/documentationSchemas.js";
import { wireLengthSchema } from "../src/utils/lengthInput.js";
import { resetConnectionMock, sendCommand } from "./helpers/connectionMock.js";

describe("wire length dispatch", () => {
  beforeEach(() => resetConnectionMock());

  it("discovers feet, resolves only tagged values, and preserves the raw response", async () => {
    sendCommand
      .mockResolvedValueOnce({
        wireUnit: "ft",
        imperial: true,
        lengthUnitTypeId: "autodesk.unit.unit:feet-1.0.0",
        documentId: 42,
      })
      .mockResolvedValueOnce({ success: true, units: "ft", point: { x: 2.75 }, unrecognised: true });

    const result = await sendDocumentationCommand("example", {
      length: wireLengthSchema.parse("2'-9\""),
      untouched: "2'-9\"",
    });

    expect(sendCommand).toHaveBeenNthCalledWith(1, "get_wire_units", {});
    expect(sendCommand).toHaveBeenNthCalledWith(2, "example", { length: 2.75, untouched: "2'-9\"" });
    expect(result.content[0].text).toContain('"units": "ft"');
    expect(result.content[0].text).toContain('"unrecognised": true');
  });
});
