import * as fs from "fs";
import * as net from "net";
import * as os from "os";
import * as path from "path";
import { afterAll, beforeAll, describe, expect, it } from "vitest";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";
import { ElicitRequestSchema } from "@modelcontextprotocol/sdk/types.js";

const SERVER_ENTRY = path.resolve("build/index.js");
const BUILD_EXISTS = fs.existsSync(SERVER_ENTRY);

function randomGuid(): string {
  const hex = (n: number) =>
    Array.from({ length: n }, () => "0123456789abcdef"[Math.floor(Math.random() * 16)]).join("");
  return `${hex(8)}-${hex(4)}-${hex(4)}-${hex(4)}-${hex(12)}`;
}

interface FakePlugin {
  port: number;
  requests: Array<Record<string, unknown>>;
  close: () => Promise<void>;
}

function startFakePlugin(sessionId: string): Promise<FakePlugin> {
  const requests: Array<Record<string, unknown>> = [];
  const activeSockets = new Set<net.Socket>();
  const server = net.createServer((socket) => {
    activeSockets.add(socket);
    socket.on("close", () => activeSockets.delete(socket));
    let buf = "";
    socket.on("data", (data) => {
      buf += typeof data === "string" ? data : data.toString("utf8");
      let parsed: Record<string, unknown>;
      try { parsed = JSON.parse(buf); } catch { return; }
      buf = "";
      requests.push(parsed);
      const reply = {
        jsonrpc: "2.0",
        id: parsed.id,
        result: {
          session: { sessionId, state: "ready", port: (server.address() as net.AddressInfo).port },
          sessions: [{ sessionId, state: "ready" }],
        },
      };
      if ((parsed.method as string) !== "mcp_session_info") {
        (reply.result as Record<string, unknown>) = { Success: true, Message: "done" };
      }
      socket.write(JSON.stringify(reply));
    });
  });
  return new Promise((resolve) => {
    server.listen(0, "127.0.0.1", () => {
      resolve({
        port: (server.address() as net.AddressInfo).port,
        requests,
        close: () => new Promise<void>((done) => {
          for (const s of activeSockets) s.destroy();
          server.close(() => done());
        }),
      });
    });
  });
}

function writeSessionFile(dir: string, sessionId: string, port: number): void {
  const record = {
    schema: 1,
    sessionId,
    pid: process.pid,
    processStartUtc: new Date().toISOString(),
    port,
    revitVersion: "2025",
    pluginVersion: "1.0.0",
    activeDocument: "test.rvt",
    openDocuments: ["test.rvt"],
    updatedUtc: new Date().toISOString(),
  };
  fs.writeFileSync(path.join(dir, `${sessionId}.json`), JSON.stringify(record));
}

describe.skipIf(!BUILD_EXISTS)("stdio E2E: session routing", () => {
  let pluginA: FakePlugin;
  let pluginB: FakePlugin;
  let sessionsDir: string;
  let sessionIdA: string;
  let sessionIdB: string;

  beforeAll(async () => {
    sessionIdA = randomGuid();
    sessionIdB = randomGuid();
    pluginA = await startFakePlugin(sessionIdA);
    pluginB = await startFakePlugin(sessionIdB);

    sessionsDir = fs.mkdtempSync(path.join(os.tmpdir(), "revit-mcp-e2e-"));
    writeSessionFile(sessionsDir, sessionIdA, pluginA.port);
    writeSessionFile(sessionsDir, sessionIdB, pluginB.port);

  }, 15_000);

  function createTransport(): StdioClientTransport {
    return new StdioClientTransport({
      command: process.execPath,
      args: [SERVER_ENTRY],
      env: {
        ...process.env,
        REVIT_MCP_SESSIONS_DIR: sessionsDir,
        REVIT_MCP_TOOL_MODE: "all",
      },
    });
  }

  afterAll(async () => {
    await pluginA.close();
    await pluginB.close();
    fs.rmSync(sessionsDir, { recursive: true, force: true });
  });

  it("blocks a no-id call when the client does not support elicitation", async () => {
    const transport = createTransport();
    const client = new Client({ name: "no-elicit", version: "1.0.0" });
    try {
      await client.connect(transport);
      const result = await client.callTool({ name: "get_document_info", arguments: {} }) as { isError?: boolean; content: Array<{ text: string }> };
      expect(result.isError).toBe(true);
      expect(result.content[0].text).toContain("Several Revit sessions are open");
      expect(pluginA.requests.filter((r) => r.method === "get_document_info")).toHaveLength(0);
      expect(pluginB.requests.filter((r) => r.method === "get_document_info")).toHaveLength(0);
    } finally {
      await client.close();
    }
  }, 15_000);

  it("uses the elicited picker choice for a no-id call", async () => {
    const transport = createTransport();
    const client = new Client(
      { name: "elicit", version: "1.0.0" },
      { capabilities: { elicitation: { form: {} } } }
    );
    client.setRequestHandler(ElicitRequestSchema, async () => ({ action: "accept", content: { revitSession: sessionIdB.slice(0, 8) } }));
    try {
      await client.connect(transport);
      const result = await client.callTool({ name: "get_document_info", arguments: {} }) as { isError?: boolean };
      expect(result.isError).not.toBe(true);
      const commandsA = pluginA.requests.filter((r) => r.method === "get_document_info");
      const commandsB = pluginB.requests.filter((r) => r.method === "get_document_info");
      expect(commandsA).toHaveLength(0);
      expect(commandsB).toHaveLength(1);
      expect(commandsB[0]).toMatchObject({ sessionId: sessionIdB });
    } finally {
      await client.close();
    }
  }, 15_000);

  it("routes an explicit revitSession token to the correct plugin", async () => {
    const transport = createTransport();
    const client = new Client({ name: "explicit", version: "1.0.0" });
    const tokenA = sessionIdA.slice(0, 8);
    try {
      await client.connect(transport);
      await client.callTool({ name: "get_document_info", arguments: { revitSession: tokenA } });
      const commands = pluginA.requests.filter((r) => r.method === "get_document_info");
      expect(commands).toHaveLength(1);
      expect(commands[0]).toMatchObject({ sessionId: sessionIdA });
    } finally {
      await client.close();
    }
  }, 15_000);
});
