import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { getUpdaterStatus } from "../updater.js";

export function registerGetServerVersionTool(server: McpServer) {
  server.tool(
    "get_server_version",
    "Report the running MCP server version and its self-update status (staged update, feed, updater switch). No Revit connection needed.",
    {},
    async () => {
      const status = getUpdaterStatus();
      return {
        content: [{ type: "text", text: JSON.stringify(status, null, 2) }],
      };
    }
  );
}
