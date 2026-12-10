import { describe, expect, it } from "vitest";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { TOOL_MANIFEST } from "../src/catalog/toolManifest.js";
import { registerGetServerVersionTool } from "../src/tools/get_server_version.js";

describe("get_server_version tool", () => {
  it("has a read-only core entry in the tool manifest", () => {
    const entry = TOOL_MANIFEST.get_server_version;
    expect(entry).toBeDefined();
    expect(entry.readOnly).toBe(true);
    expect(entry.catalogs).toContain("core");
  });

  it("returns exactly the frozen status shape", async () => {
    const server = new McpServer({ name: "test", version: "1.0.0" });
    registerGetServerVersionTool(server);
    const client = new Client({ name: "test-client", version: "1.0.0" });
    const [clientTransport, serverTransport] = InMemoryTransport.createLinkedPair();
    await Promise.all([client.connect(clientTransport), server.connect(serverTransport)]);

    try {
      const result = (await client.callTool({ name: "get_server_version", arguments: {} })) as {
        content: Array<{ text: string }>;
        isError?: boolean;
      };
      expect(result.isError).toBeUndefined();
      const status = JSON.parse(result.content[0].text) as Record<string, unknown>;
      expect(Object.keys(status).sort()).toEqual(
        ["feedUrl", "stagedVersion", "updateAvailable", "updaterEnabled", "version"].sort()
      );
      expect(status.version).toMatch(/^\d+\.\d+\.\d+/);
      expect(status.updateAvailable).toBe(false);
      expect(status.stagedVersion).toBeNull();
      expect(status.feedUrl).toMatch(/^https?:\/\//);
      expect(status.updaterEnabled).toBe(true);
    } finally {
      await client.close();
      await server.close();
    }
  });
});
