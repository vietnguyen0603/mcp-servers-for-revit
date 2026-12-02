import { promises as fs } from "fs";
import { z } from "zod";
import { PNG } from "pngjs";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { elementIdSchema } from "../utils/documentationSchemas.js";
import { absoluteFolderSchema } from "../utils/exportSchemas.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { downscale, encodePng, loadPng, rgbaRegionReader, resolveRegion, type RgbaImage } from "../utils/imageRaster.js";
import { pixelRegionSchema } from "../utils/imageToolSchemas.js";

interface CaptureResult {
  success?: boolean;
  Success?: boolean;
  message?: string;
  Message?: string;
  response?: { file?: string; imageBase64?: string | null };
  Response?: { file?: string; imageBase64?: string | null };
}

export function registerCaptureViewTool(server: McpServer) {
  server.tool(
    "capture_view",
    "Refresh the active Revit view (or switch to viewId), zoom it to fit (optionally zooming to the bounding box of given elementIds) and return a PNG screenshot of it, so you can check the result of your work visually. Zoom into a detail by cropping the captured view to a pixel region. Changes only the zoom and active view, never the model.",
    {
      viewId: elementIdSchema.optional().describe("View or sheet to activate and capture (default active view)"),
      zoomToFit: z.boolean().optional().default(true).describe("Zoom to fit before capturing"),
      elementIds: z
        .array(elementIdSchema)
        .optional()
        .describe(
          "Optional element ids to zoom the view to fit before capturing; the view is zoomed to the bounding box of these elements (elements not visible in the view are skipped and reported in the result)"
        ),
      pixelSize: z
        .number()
        .int()
        .min(256)
        .max(4096)
        .optional()
        .default(1600)
        .describe("Image width in pixels (256-4096)"),
      restoreActiveView: z
        .boolean()
        .optional()
        .describe(
          "Switch back to the previously active view after capturing (and close the captured view's window if the capture opened it), so the captured view can be deleted afterwards. Default false"
        ),
      folder: absoluteFolderSchema
        .optional()
        .describe("Folder for the PNG (default the system temp folder\\revit-mcp-captures)"),
      region: pixelRegionSchema
        .optional()
        .describe("Crop the captured image to this rectangle in pixels {x0,y0,x1,y1} (x1/y1 exclusive, clamped); default whole image"),
    },
    async (args) => {
      let result: CaptureResult;
      const { region, ...captureArgs } = args;
      try {
        result = (await withRevitConnection((revitClient) =>
          revitClient.sendCommand("capture_view", { ...captureArgs, includeImage: true })
        )) as CaptureResult;
      } catch (error) {
        return {
          content: [{ type: "text" as const, text: `capture_view failed: ${error instanceof Error ? error.message : String(error)}` }],
          isError: true,
        };
      }

      // The plugin returns the PNG inline (needed when this server runs on
      // another machine); older plugins only return the file path
      const payload = result?.response ?? result?.Response;
      const inline = payload?.imageBase64;
      if (payload) delete payload.imageBase64;
      const file = payload?.file;
      let summary = { type: "text" as const, text: JSON.stringify(result, null, 2) };
      if ((result?.success ?? result?.Success) === false || (!file && !inline)) {
        return { content: [summary], isError: true };
      }
      if (!region) {
        if (inline) {
          return { content: [{ type: "image" as const, data: inline, mimeType: "image/png" }, summary] };
        }

        try {
          const data = (await fs.readFile(file!)).toString("base64");
          return { content: [{ type: "image" as const, data, mimeType: "image/png" }, summary] };
        } catch (error) {
          return {
            content: [
              summary,
              { type: "text" as const, text: `Could not read ${file}: ${error instanceof Error ? error.message : String(error)}` },
            ],
            isError: true,
          };
        }
      }

      try {
        const image = inline ? decodeInlinePng(inline) : await loadPng(file!, "capture");
        const resolved = resolveRegion(image.width, image.height, region);
        const cropped = encodePng(
          resolved.width,
          resolved.height,
          downscale(resolved.width, resolved.height, rgbaRegionReader(image, resolved), resolved.width, resolved.height)
        );
        summary = {
          type: "text",
          text: JSON.stringify({ ...result, region: resolved, originalImageSize: { width: image.width, height: image.height } }, null, 2),
        };
        return { content: [{ type: "image" as const, data: cropped.toString("base64"), mimeType: "image/png" }, summary] };
      } catch (error) {
        return {
          content: [
            summary,
            { type: "text" as const, text: `Could not crop capture: ${error instanceof Error ? error.message : String(error)}` },
          ],
          isError: true,
        };
      }
    }
  );
}

function decodeInlinePng(data: string): RgbaImage {
  try {
    const png = PNG.sync.read(Buffer.from(data, "base64"));
    return { width: png.width, height: png.height, data: png.data };
  } catch (error) {
    throw new Error(`Could not decode inline PNG: ${error instanceof Error ? error.message : String(error)}`);
  }
}
