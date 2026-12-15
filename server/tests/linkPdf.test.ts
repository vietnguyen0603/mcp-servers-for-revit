import { beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("../src/utils/ConnectionManager.js", async () =>
  await import("./helpers/connectionMock.js")
);

import { TOOL_MANIFEST } from "../src/catalog/toolManifest.js";
import { registerLinkPdfTool } from "../src/tools/link_pdf.js";
import { resetConnectionMock, sendCommand } from "./helpers/connectionMock.js";
import { createFakeMcpServer } from "./helpers/fakeMcpServer.js";

function setup() {
  const { server, getTool } = createFakeMcpServer();
  registerLinkPdfTool(server);
  return getTool;
}

describe("link_pdf tool", () => {
  beforeEach(() => {
    resetConnectionMock();
    sendCommand.mockResolvedValue({ Success: true, Message: "ok", Response: {} });
  });

  it("forwards link_pdf with dialog defaults", async () => {
    await setup()("link_pdf").invoke({ path: "D:\\jobs\\P181\\underlay.pdf" });
    expect(sendCommand).toHaveBeenCalledWith(
      "link_pdf",
      {
        path: "D:\\jobs\\P181\\underlay.pdf",
        mode: "link",
        page: 1,
        placementPoint: "center",
      },
      180000
    );
  });

  it("accepts an explicit full call", () => {
    expect(() =>
      setup()("link_pdf").parse({
        path: "\\\\server\\share\\detail.PDF",
        mode: "import",
        viewId: 1234,
        page: 7,
        location: { x: 100, y: 200 },
        placementPoint: "topLeft",
      })
    ).not.toThrow();
  });

  it("documents active-wire-unit locations and rejects non-finite coordinates", () => {
    const tool = setup()("link_pdf");
    expect(tool.description).toMatch(/active wire unit/);
    expect(() => tool.parse({ path: "C:\\a\\b.pdf", location: { x: Infinity, y: 0 } })).toThrow();
    expect(() => tool.parse({ path: "C:\\a\\b.pdf", location: { x: 0, y: 0, z: 0 } })).toThrow();
  });
  it("rejects relative paths, non-PDF files and bad enums", () => {
    const tool = setup()("link_pdf");
    expect(() => tool.parse({ path: "plans/detail.pdf" })).toThrow();
    expect(() => tool.parse({ path: "C:\\a\\b.dwg" })).toThrow();
    expect(() => tool.parse({ path: "C:\\a\\b.pdf", mode: "embed" })).toThrow();
    expect(() => tool.parse({ path: "C:\\a\\b.pdf", placementPoint: "top" })).toThrow();
  });

  it("is listed as a writable tool", () => {
    expect(TOOL_MANIFEST.link_pdf).toMatchObject({
      catalogs: ["structure", "architecture", "annotate"],
      readOnly: false,
    });
  });
});
