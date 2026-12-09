import { beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("../src/utils/ConnectionManager.js", async () =>
  await import("./helpers/connectionMock.js")
);

import { z } from "zod";
import { TOOL_MANIFEST } from "../src/catalog/toolManifest.js";
import { compareDocumentsShape, registerCompareDocumentsTool } from "../src/tools/compare_documents.js";
import { editFamilyShape, registerEditFamilyTool } from "../src/tools/edit_family.js";
import { findReplaceTextShape, registerFindReplaceTextTool } from "../src/tools/find_replace_text.js";
import { getRevitSessionShape, registerGetRevitSessionTool } from "../src/tools/get_revit_session.js";
import { registerSendCodeToRevitTool, sendCodeToRevitShape } from "../src/tools/send_code_to_revit.js";
import { resetConnectionMock, sendCommand } from "./helpers/connectionMock.js";
import { createFakeMcpServer } from "./helpers/fakeMcpServer.js";

function setup() {
  const { server, getTool } = createFakeMcpServer();
  registerGetRevitSessionTool(server);
  registerFindReplaceTextTool(server);
  registerCompareDocumentsTool(server);
  registerEditFamilyTool(server);
  registerSendCodeToRevitTool(server);
  return getTool;
}

describe("phase two tool facades", () => {
  beforeEach(() => {
    resetConnectionMock();
    sendCommand.mockResolvedValue({ Success: true });
  });

  it("applies all documented defaults", () => {
    expect(z.object(getRevitSessionShape).parse({})).toEqual({ includeOpenDocuments: true });
    expect(z.object(findReplaceTextShape).parse({ find: "old", replace: "new" })).toMatchObject({
      caseSensitive: false,
      wholeWord: false,
      includeGrouped: true,
      dryRun: true,
      maxReplacements: 5000,
    });
    expect(z.object(editFamilyShape).parse({ target: { familyNameOrId: "Door" }, edits: [{ parameter: "Width", kind: "set", value: "900" }] }).dryRun).toBe(true);
    expect(z.object(sendCodeToRevitShape).parse({ code: "return null;" })).toMatchObject({
      transactionMode: "auto",
      failurePolicy: "safe",
      dryRun: false,
    });
  });

  it("rejects invalid documented inputs", () => {
    expect(() => z.object(findReplaceTextShape).parse({ find: "x".repeat(1025), replace: "" })).toThrow();
    expect(() => z.object(findReplaceTextShape).parse({ find: "x", replace: "", maxReplacements: 5001 })).toThrow();
    expect(() => z.object(editFamilyShape).parse({ target: {}, edits: [{ parameter: "P", kind: "formula", value: "1" }] })).toThrow();
    expect(() => z.object(sendCodeToRevitShape).parse({ code: "x", failurePolicy: "invalid" })).toThrow();
    expect(() => z.object(findReplaceTextShape).parse({ find: "", replace: "x" })).toThrow();
    expect(() => z.object(editFamilyShape).parse({ target: { familyNameOrId: "Door" }, edits: [{ parameter: "P", kind: "other", value: "1" }] })).toThrow();
    expect(() => z.object(editFamilyShape).parse({ target: { familyNameOrId: "Door" }, edits: [] })).toThrow();
    expect(() => z.object(compareDocumentsShape).parse({ categories: [""] })).toThrow();

  });

  it("dispatches documented commands with their timeouts", async () => {
    const getTool = setup();
    await getTool("get_revit_session").invoke({ includeOpenDocuments: false });
    expect(sendCommand).toHaveBeenLastCalledWith("get_revit_session", { includeOpenDocuments: false }, 60000);
    await getTool("find_replace_text").invoke({ find: "old", replace: "new" });
    expect(sendCommand).toHaveBeenLastCalledWith("find_replace_text", {
      find: "old", replace: "new", caseSensitive: false, wholeWord: false, includeGrouped: true, dryRun: true, maxReplacements: 5000,
    }, 600000);
    await getTool("compare_documents").invoke({ documentA: "A", documentB: "B" });
    expect(sendCommand).toHaveBeenLastCalledWith("compare_documents", { documentA: "A", documentB: "B" }, 300000);
    await getTool("edit_family").invoke({ target: { familyNameOrId: "Door" }, edits: [{ parameter: "Width", kind: "set", value: "900" }] });
    expect(sendCommand).toHaveBeenLastCalledWith("edit_family", {
      target: { familyNameOrId: "Door" }, edits: [{ parameter: "Width", kind: "set", value: "900" }], dryRun: true,
    }, 600000);
  });

  it("passes send_code extensions through while retaining the raw-code gate", async () => {
    const previous = process.env.REVIT_MCP_ALLOW_RAW_CODE;
    const getTool = setup();
    process.env.REVIT_MCP_ALLOW_RAW_CODE = "1";
    try {
      await getTool("send_code_to_revit").invoke({
        code: "return null;", parameters: ["one"], failurePolicy: "raw", dryRun: true, outFile: "C:/Temp/result.json",
      });
      expect(sendCommand).toHaveBeenLastCalledWith("send_code_to_revit", {
        code: "return null;", parameters: ["one"], transactionMode: "auto", failurePolicy: "raw", dryRun: true, outFile: "C:/Temp/result.json",
      });
    } finally {
      if (previous === undefined) delete process.env.REVIT_MCP_ALLOW_RAW_CODE;
      else process.env.REVIT_MCP_ALLOW_RAW_CODE = previous;
    }
  });

  it("places the tools in the documented catalogs", () => {
    expect(TOOL_MANIFEST.get_revit_session).toMatchObject({ catalogs: ["core"], readOnly: true });
    expect(TOOL_MANIFEST.find_replace_text).toMatchObject({ catalogs: ["annotate"], readOnly: false });
    expect(TOOL_MANIFEST.compare_documents).toMatchObject({ catalogs: ["analyze", "core"], readOnly: true });
    expect(TOOL_MANIFEST.edit_family).toMatchObject({ catalogs: ["architecture", "structure"], readOnly: false });
  });

  it("refuses an edit_family call without edits or saveAs", async () => {
    const getTool = setup();
    const result = await getTool("edit_family").invoke({ target: { familyNameOrId: "Door" } });
    expect(result.isError).toBe(true);
    expect(sendCommand).not.toHaveBeenCalled();
  });
});
