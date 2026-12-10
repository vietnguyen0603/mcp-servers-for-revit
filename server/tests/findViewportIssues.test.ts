import { beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("../src/utils/ConnectionManager.js", async () =>
  await import("./helpers/connectionMock.js")
);

import { TOOL_MANIFEST } from "../src/catalog/toolManifest.js";
import { registerFindViewportIssuesTool } from "../src/tools/find_viewport_issues.js";
import { resetConnectionMock, sendCommand } from "./helpers/connectionMock.js";
import { createFakeMcpServer } from "./helpers/fakeMcpServer.js";

function setup() {
  const { server, getTool } = createFakeMcpServer();
  registerFindViewportIssuesTool(server);
  return getTool;
}

describe("find_viewport_issues", () => {
  beforeEach(() => {
    resetConnectionMock();
    sendCommand.mockResolvedValue({ success: true, message: "ok", response: {} });
  });

  it("registers read-only in the views catalog and documents the QA scope", () => {
    const tool = setup()("find_viewport_issues");
    expect(TOOL_MANIFEST.find_viewport_issues).toMatchObject({ catalogs: ["views"], readOnly: true });
    expect(tool.description).toMatch(/Read-only/);
    expect(tool.description).toMatch(/no transaction/);
    expect(tool.description).toMatch(/millimetres/);
    expect(tool.description).toMatch(/bboxMm/);
    expect(tool.description).toMatch(/update_viewports/);
    expect(tool.description).toMatch(/place_viewport/);
    expect(tool.description).toMatch(/find_tag_overlaps/);
    expect(tool.description).toMatch(/audit_detail_library/);
  });

  it("applies defaults and forwards the command", async () => {
    const tool = setup()("find_viewport_issues");
    await tool.invoke({});
    expect(sendCommand).toHaveBeenCalledWith("find_viewport_issues", { toleranceMm: 0 });

    await tool.invoke({ sheetIds: ["101", "102"], toleranceMm: 5 });
    expect(sendCommand).toHaveBeenLastCalledWith("find_viewport_issues", {
      sheetIds: ["101", "102"],
      toleranceMm: 5,
    });
  });

  it("rejects negative or non-finite toleranceMm", () => {
    const tool = setup()("find_viewport_issues");
    expect(tool.parse({ toleranceMm: 0 })).toMatchObject({ toleranceMm: 0 });
    expect(() => tool.parse({ toleranceMm: -1 })).toThrow();
    expect(() => tool.parse({ toleranceMm: NaN })).toThrow();
    expect(() => tool.parse({ toleranceMm: Infinity })).toThrow();
  });

  it("caps sheetIds at 200 and enforces element-id string format", () => {
    const tool = setup()("find_viewport_issues");
    expect(tool.parse({ sheetIds: Array.from({ length: 200 }, (_, i) => String(i + 1)) })).toHaveProperty("sheetIds");
    expect(() => tool.parse({ sheetIds: Array.from({ length: 201 }, (_, i) => String(i + 1)) })).toThrow();
    expect(() => tool.parse({ sheetIds: [101] })).toThrow();
    expect(() => tool.parse({ sheetIds: ["0"] })).toThrow();
    expect(() => tool.parse({ sheetIds: ["-5"] })).toThrow();
    expect(() => tool.parse({ sheetIds: ["1.5"] })).toThrow();
  });
});
