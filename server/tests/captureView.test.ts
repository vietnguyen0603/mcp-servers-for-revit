import { mkdtempSync, writeFileSync } from "fs";
import { tmpdir } from "os";
import path from "path";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { downscale, encodePng, rgbaRegionReader, resolveRegion, type RgbaImage } from "../src/utils/imageRaster.js";

vi.mock("../src/utils/ConnectionManager.js", async () =>
  await import("./helpers/connectionMock.js")
);

import { registerCaptureViewTool } from "../src/tools/capture_view.js";
import { resetConnectionMock, sendCommand } from "./helpers/connectionMock.js";
import { createFakeMcpServer } from "./helpers/fakeMcpServer.js";

function setup() {
  const { server, getTool } = createFakeMcpServer();
  registerCaptureViewTool(server);
  return getTool("capture_view");
}

function image(width: number, height: number): RgbaImage {
  const data = Buffer.alloc(width * height * 4, 255);
  for (let i = 0; i < width * height; i++) {
    data[i * 4] = i * 17;
    data[i * 4 + 1] = i * 29;
    data[i * 4 + 2] = i * 43;
  }
  return { width, height, data };
}

function croppedPng(source: RgbaImage, region: { x0: number; y0: number; x1: number; y1: number }) {
  const resolved = resolveRegion(source.width, source.height, region);
  return encodePng(
    resolved.width,
    resolved.height,
    downscale(resolved.width, resolved.height, rgbaRegionReader(source, resolved), resolved.width, resolved.height)
  );
}

describe("capture_view", () => {
  beforeEach(() => {
    resetConnectionMock();
  });

  it("dispatches with defaults and returns the PNG as image content", async () => {
    const file = path.join(mkdtempSync(path.join(tmpdir(), "capture-")), "capture.png");
    writeFileSync(file, Buffer.from([0x89, 0x50, 0x4e, 0x47]));
    sendCommand.mockResolvedValue({ Success: true, Message: "Captured", Response: { file, viewId: 7 } });

    const result = (await setup().invoke({})) as unknown as {
      content: Array<{ type: string; data?: string; mimeType?: string }>;
      isError?: boolean;
    };

    expect(sendCommand).toHaveBeenCalledWith("capture_view", { zoomToFit: true, pixelSize: 1600, includeImage: true });
    expect(result.isError).toBeUndefined();
    expect(result.content[0]).toEqual({ type: "image", data: "iVBORw==", mimeType: "image/png" });
    expect(result.content[1].type).toBe("text");
  });

  it("uses the inline PNG from the plugin without reading the file", async () => {
    sendCommand.mockResolvedValue({
      Success: true,
      Message: "Captured",
      Response: { file: "C:\\on\\another\\pc.png", imageBase64: "iVBORw==", viewId: 7 },
    });

    const result = (await setup().invoke({})) as unknown as {
      content: Array<{ type: string; data?: string; text?: string }>;
      isError?: boolean;
    };

    expect(result.isError).toBeUndefined();
    expect(result.content[0]).toEqual({ type: "image", data: "iVBORw==", mimeType: "image/png" });
    expect(result.content[1].text).not.toContain("imageBase64");
  });

  it("crops an inline PNG at native scale and reports its source region", async () => {
    const source = image(4, 3);
    const sourcePng = encodePng(source.width, source.height, source.data);
    sendCommand.mockResolvedValue({ Success: true, Response: { imageBase64: sourcePng.toString("base64") } });

    const result = (await setup().invoke({ region: { x0: 1, y0: 1, x1: 3, y1: 3 } })) as unknown as {
      content: Array<{ type: string; data?: string; text?: string }>;
      isError?: boolean;
    };

    expect(result.isError).toBeUndefined();
    expect(result.content[0].data).toBe(croppedPng(source, { x0: 1, y0: 1, x1: 3, y1: 3 }).toString("base64"));
    expect(JSON.parse(result.content[1].text!)).toMatchObject({
      region: { x: 1, y: 1, width: 2, height: 2 },
      originalImageSize: { width: 4, height: 3 },
    });
    expect(sendCommand).toHaveBeenCalledWith("capture_view", { zoomToFit: true, pixelSize: 1600, includeImage: true });
  });

  it("crops a PNG returned by file path", async () => {
    const source = image(3, 2);
    const file = path.join(mkdtempSync(path.join(tmpdir(), "capture-")), "capture.png");
    writeFileSync(file, encodePng(source.width, source.height, source.data));
    sendCommand.mockResolvedValue({ Success: true, Response: { file } });

    const result = (await setup().invoke({ region: { x0: 1, y0: 0, x1: 3, y1: 2 } })) as unknown as {
      content: Array<{ type: string; data?: string }>;
    };

    expect(result.content[0].data).toBe(croppedPng(source, { x0: 1, y0: 0, x1: 3, y1: 2 }).toString("base64"));
  });

  it("clamps a requested region to the image bounds", async () => {
    const source = image(4, 3);
    sendCommand.mockResolvedValue({ Success: true, Response: { imageBase64: encodePng(4, 3, source.data).toString("base64") } });

    const result = (await setup().invoke({ region: { x0: 2, y0: 1, x1: 20, y1: 20 } })) as unknown as {
      content: Array<{ text?: string }>;
    };

    expect(JSON.parse(result.content[1].text!)).toMatchObject({
      region: { x: 2, y: 1, width: 2, height: 2 },
      originalImageSize: { width: 4, height: 3 },
    });
  });

  it("returns an error when the region does not overlap the image", async () => {
    const source = image(4, 3);
    sendCommand.mockResolvedValue({ Success: true, Response: { imageBase64: encodePng(4, 3, source.data).toString("base64") } });

    const result = await setup().invoke({ region: { x0: 9, y0: 0, x1: 10, y1: 1 } });

    expect(result.isError).toBe(true);
    expect(result.content[1].text).toContain("does not overlap the 4x3 image");
  });

  it("flags Revit failures as errors without reading a file", async () => {
    sendCommand.mockResolvedValue({ Success: false, Message: "View 9 was not found." });
    const result = await setup().invoke({ viewId: 9 });
    expect(result.isError).toBe(true);
    expect(result.content).toHaveLength(1);
  });

  it("forwards restoreActiveView only when given", async () => {
    sendCommand.mockResolvedValue({ Success: false, Message: "x" });
    await setup().invoke({ viewId: 5, restoreActiveView: true });
    expect(sendCommand).toHaveBeenCalledWith("capture_view", {
      viewId: 5,
      zoomToFit: true,
      pixelSize: 1600,
      restoreActiveView: true,
      includeImage: true,
    });
    expect(() => setup().parse({ restoreActiveView: "yes" })).toThrow();
  });

  it("forwards elementIds so Revit zooms to fit them, with region still applied server-side", async () => {
    const source = image(4, 3);
    sendCommand.mockResolvedValue({ Success: true, Response: { imageBase64: encodePng(4, 3, source.data).toString("base64") } });

    const result = (await setup().invoke({ elementIds: [123, 456], region: { x0: 1, y0: 1, x1: 3, y1: 3 } })) as unknown as {
      content: Array<{ type: string; data?: string }>;
      isError?: boolean;
    };

    expect(sendCommand).toHaveBeenCalledWith("capture_view", {
      elementIds: [123, 456],
      zoomToFit: true,
      pixelSize: 1600,
      includeImage: true,
    });
    expect(result.isError).toBeUndefined();
    expect(result.content[0].data).toBe(croppedPng(source, { x0: 1, y0: 1, x1: 3, y1: 3 }).toString("base64"));
  });

  it("omits elementIds from the payload when not provided", async () => {
    sendCommand.mockResolvedValue({ Success: false, Message: "x" });
    await setup().invoke({ viewId: 3 });

    expect(sendCommand).toHaveBeenCalledWith("capture_view", { viewId: 3, zoomToFit: true, pixelSize: 1600, includeImage: true });
    expect(sendCommand.mock.calls.at(-1)?.[1]).not.toHaveProperty("elementIds");
  });

  it("validates elementIds entries", () => {
    const tool = setup();
    expect(() => tool.parse({ elementIds: [1.5] })).toThrow();
    expect(() => tool.parse({ elementIds: [""] })).toThrow();
    expect(tool.parse({ elementIds: [10, 20] })).toMatchObject({ elementIds: [10, 20] });
  });

  it("validates input bounds", () => {
    const tool = setup();
    expect(() => tool.parse({ pixelSize: 8000 })).toThrow();
    expect(() => tool.parse({ folder: "relative/dir" })).toThrow(/absolute/);
    expect(tool.parse({ viewId: 1, zoomToFit: false, folder: "C:\\Captures" })).toBeTruthy();
  });
});
