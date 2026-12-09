import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { sendDocumentationCommand } from "../utils/documentationSchemas.js";

export const getRevitSessionShape = {
  includeOpenDocuments: z.boolean().default(true).describe("Include a compact list of all open Revit documents"),
};

export function registerGetRevitSessionTool(server: McpServer) {
  server.tool(
    "get_revit_session",
    "Get the connected Revit session identity (machine, Windows user, Revit user, process id, version), the active document and the UI state. Read-only; documentIsModifiable and an activated viewport or sheet are proxies only, because the Revit API cannot reliably detect a pending modal dialog.",
    getRevitSessionShape,
    async (args) => sendDocumentationCommand("get_revit_session", args, 60000)
  );
}
