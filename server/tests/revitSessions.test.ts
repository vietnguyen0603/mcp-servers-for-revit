import { spawn, spawnSync } from "child_process";
import * as fs from "fs";
import * as net from "net";
import * as os from "os";
import * as path from "path";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { z } from "zod";
import { ToolCatalog } from "../src/catalog/ToolCatalog.js";
import { registerRevitSessionTools } from "../src/tools/revit_sessions.js";
import { createFakeMcpServer } from "./helpers/fakeMcpServer.js";
import { currentRevitTarget, runWithRevitTarget } from "../src/utils/revitTarget.js";
import { withRevitConnection } from "../src/utils/ConnectionManager.js";
import { RevitSessionGate, type ElicitFn } from "../src/utils/sessionGate.js";
import type { ElicitRequestFormParams } from "@modelcontextprotocol/sdk/types.js";
import {
  discoverRevitSessions,
  formatSessionList,
  probeSessionInfo,
  resolveSessionToken,
  sessionDisplayToken,
  sessionLabel,
  type RevitSessionInfo,
} from "../src/utils/revitSessions.js";

/** A fake Revit plugin: answers JSON-RPC over TCP like the real socket service. */
interface FakePlugin {
  port: number;
  requests: Array<Record<string, unknown>>;
  responseDelays: Array<number>;
  close: () => Promise<void>;
  openSockets: () => number;
  closedSockets: () => number;
  maxConcurrent: () => number;
}

function startFakePlugin(respond: (request: Record<string, unknown>) => unknown): Promise<FakePlugin> {
  const requests: Array<Record<string, unknown>> = [];
  const responseDelays: number[] = [];
  let concurrent = 0;
  let maxConcurrent = 0;
  let open = 0;
  let closed = 0;
  const server = net.createServer((socket) => {
    concurrent += 1;
    open += 1;
    maxConcurrent = Math.max(maxConcurrent, concurrent);
    let buffer = "";
    socket.on("data", (data) => {
      buffer += data.toString();
      let parsed: Record<string, unknown>;
      try {
        parsed = JSON.parse(buffer);
      } catch {
        return;
      }
      buffer = "";
      requests.push(parsed);
      const started = Date.now();
      void Promise.resolve(respond(parsed)).then((reply) => {
        responseDelays.push(Date.now() - started);
        if (reply !== null && reply !== undefined) {
          socket.write(JSON.stringify({ ...(reply as object), id: parsed.id }));
        }
      });
    });
    socket.on("close", () => {
      concurrent -= 1;
      open -= 1;
      closed += 1;
    });
  });
  return new Promise((resolve) => {
    server.listen(0, "127.0.0.1", () => {
      resolve({
        port: (server.address() as net.AddressInfo).port,
        requests,
        responseDelays,
        close: () =>
          new Promise<void>((done) => {
            server.close(() => done());
            server.closeAllConnections?.();
          }),
        openSockets: () => open,
        closedSockets: () => closed,
        maxConcurrent: () => maxConcurrent,
      });
    });
  });
}

function sessionInfoReply(session: Record<string, unknown>) {
  return { jsonrpc: "2.0", result: { session, sessions: [session] } };
}

function methodNotFoundReply() {
  return { jsonrpc: "2.0", error: { code: -32601, message: "Method not found: mcp_session_info" } };
}

function commandReply() {
  return { jsonrpc: "2.0", result: { Success: true, Message: "done" } };
}

async function freePort(): Promise<number> {
  const server = net.createServer();
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const port = (server.address() as net.AddressInfo).port;
  await new Promise<void>((resolve) => server.close(() => resolve()));
  return port;
}

function randomGuid(): string {
  const hex = (n: number) =>
    Array.from({ length: n }, () => "0123456789abcdef"[Math.floor(Math.random() * 16)]).join("");
  return `${hex(8)}-${hex(4)}-${hex(4)}-${hex(4)}-${hex(12)}`;
}

function startLivePid(): { pid: number; stop: () => void } {
  const child = spawn(process.execPath, ["-e", "setTimeout(() => {}, 600000)"], { stdio: "ignore" });
  return { pid: child.pid!, stop: () => child.kill() };
}

function deadPid(): number {
  const child = spawnSync(process.execPath, ["-e", "process.exit(0)"]);
  return child.pid ?? 1;
}

interface SessionFileOverrides {
  schema?: unknown;
  sessionId?: string;
  pid?: number;
  processStartUtc?: string;
  port?: number;
  revitVersion?: string;
  activeDocument?: string | null;
  openDocuments?: string[];
  updatedUtc?: string;
  fileName?: string;
}

function writeSessionFile(dir: string, overrides: SessionFileOverrides = {}): Record<string, unknown> {
  const record = {
    schema: 1,
    sessionId: randomGuid(),
    pid: process.pid,
    processStartUtc: new Date().toISOString(),
    port: 8080,
    revitVersion: "2025",
    pluginVersion: "test",
    activeDocument: null as string | null,
    openDocuments: [] as string[],
    updatedUtc: new Date().toISOString(),
    ...overrides,
  };
  const fileName = overrides.fileName ?? `${record.pid}.json`;
  fs.writeFileSync(path.join(dir, fileName), JSON.stringify(record));
  return record;
}

function makeSessionsDir(): string {
  return fs.mkdtempSync(path.join(os.tmpdir(), "revit-mcp-sessions-"));
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe("session file validation", () => {
  it("skips malformed files, unknown schemas and dead pids", async () => {
    const dir = makeSessionsDir();
    const fallback = await freePort();
    const dead = deadPid();
    const alive = startLivePid();
    try {
      const good = writeSessionFile(dir, { pid: alive.pid, port: fallback });
      fs.writeFileSync(path.join(dir, "not-json.json"), "{oops");
      writeSessionFile(dir, { schema: 2, fileName: "schema2.json" });
      writeSessionFile(dir, { pid: dead, fileName: `${dead}.json` });
      writeSessionFile(dir, { sessionId: "not-a-guid", fileName: "badguid.json" });
      writeSessionFile(dir, { port: 99999, fileName: "badport.json" });
      writeSessionFile(dir, { processStartUtc: "yesterday", fileName: "badstart.json" });

      const sessions = await discoverRevitSessions({
        sessionsDir: dir,
        env: {},
        probeTimeoutMs: 100,
        fallbackPort: fallback + 1,
      });

      expect(sessions).toHaveLength(1);
      expect(sessions[0]).toMatchObject({ sessionId: good.sessionId, port: fallback, state: "unknown" });
    } finally {
      alive.stop();
      fs.rmSync(dir, { recursive: true, force: true });
    }
  });

  it("never deletes or writes session files", async () => {
    const dir = makeSessionsDir();
    const fallback = await freePort();
    const alive = startLivePid();
    try {
      writeSessionFile(dir, { pid: alive.pid, port: fallback });
      const before = fs.readdirSync(dir).sort();
      await discoverRevitSessions({ sessionsDir: dir, env: {}, probeTimeoutMs: 50, fallbackPort: fallback + 1 });
      expect(fs.readdirSync(dir).sort()).toEqual(before);
    } finally {
      alive.stop();
      fs.rmSync(dir, { recursive: true, force: true });
    }
  });
});

describe("session probe encoding", () => {
  it("preserves a Vietnamese probe response split inside a UTF-8 character", async () => {
    const sessionId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    const server = net.createServer((socket) => {
      socket.once("data", () => {
        const response = Buffer.from(JSON.stringify({
          jsonrpc: "2.0",
          id: "probe",
          result: { session: { sessionId, state: "ready", activeDocument: "Đã xử lý.rvt" } },
        }));
        const splitAt = response.indexOf(Buffer.from("Đ")) + 1;
        socket.write(response.subarray(0, splitAt));
        socket.write(response.subarray(splitAt));
      });
    });
    await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
    try {
      const port = (server.address() as net.AddressInfo).port;
      await expect(probeSessionInfo("127.0.0.1", port)).resolves.toMatchObject({
        kind: "info",
        session: { sessionId, activeDocument: "Đã xử lý.rvt" },
      });
    } finally {
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
  });
});

describe("discovery over fake plugin sockets", () => {
  let dir: string;
  let cleanup: Array<() => void> = [];
  let plugins: FakePlugin[] = [];

  beforeEach(() => {
    dir = makeSessionsDir();
    cleanup = [];
    plugins = [];
  });

  afterEach(async () => {
    for (const plugin of plugins) await plugin.close();
    for (const stop of cleanup) stop();
    fs.rmSync(dir, { recursive: true, force: true });
  });

  async function startPlugin(respond: (request: Record<string, unknown>) => unknown): Promise<FakePlugin> {
    const plugin = await startFakePlugin(respond);
    plugins.push(plugin);
    return plugin;
  }

  async function livePid(): Promise<{ pid: number; stop: () => void }> {
    const live = startLivePid();
    cleanup.push(live.stop);
    return live;
  }

  it("confirms a matching session via mcp_session_info and takes its live state", async () => {
    const plugin = await startPlugin((request) =>
      request.method === "mcp_session_info"
        ? sessionInfoReply({
            sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
            pid: 4120,
            revitVersion: "2026",
            activeDocument: "Tower A",
            state: "busy",
          })
        : commandReply()
    );
    const live = await livePid();
    writeSessionFile(dir, {
      sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      pid: live.pid,
      port: plugin.port,
      activeDocument: "Tower A",
      openDocuments: ["Tower A", "Tower A coordination"],
    });
    const fallback = await freePort();

    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 500,
      fallbackPort: fallback,
    });

    expect(sessions).toHaveLength(1);
    expect(sessions[0]).toMatchObject({
      id: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      pid: 4120,
      port: plugin.port,
      revitVersion: "2026",
      activeDocument: "Tower A",
      openDocuments: ["Tower A", "Tower A coordination"],
      state: "busy",
    });
    expect(plugin.requests[0]).toMatchObject({ method: "mcp_session_info", params: {} });
  });

  it("drops a stale file whose port now runs a different session", async () => {
    let pluginPort = 0;
    const plugin = await startPlugin(() =>
      sessionInfoReply({ sessionId: "11111111-2222-3333-4444-555555555555", pid: 99, port: pluginPort, state: "ready" })
    );
    pluginPort = plugin.port;
    const live = await livePid();
    writeSessionFile(dir, {
      sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      pid: live.pid,
      port: plugin.port,
    });
    const fallback = await freePort();

    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 500,
      fallbackPort: fallback,
    });

    expect(sessions).toHaveLength(1);
    expect(sessions[0].sessionId).toBe("11111111-2222-3333-4444-555555555555");
    expect(sessions[0].port).toBe(plugin.port);
    expect(sessions[0].pid).toBe(99);
  });

  it("keeps an alive session whose probe never answers, with state unknown", async () => {
    const plugin = await startPlugin(() => null);
    const live = await livePid();
    const file = writeSessionFile(dir, { pid: live.pid, port: plugin.port, activeDocument: "Tower A" });
    const fallback = await freePort();

    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 150,
      fallbackPort: fallback,
    });

    expect(sessions).toHaveLength(1);
    expect(sessions[0]).toMatchObject({
      sessionId: file.sessionId,
      port: plugin.port,
      state: "unknown",
      activeDocument: "Tower A",
    });
  });

  it("probes candidates in parallel, not port by port", async () => {
    const arrivals: number[] = [];
    const guids = ["aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeee01", "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeee02"];
    const respondAfter = (delayMs: number) => async (request: Record<string, unknown>) => {
      const index = arrivals.length;
      arrivals.push(Date.now());
      await new Promise((resolve) => setTimeout(resolve, delayMs));
      return sessionInfoReply({ sessionId: guids[index], state: "ready" });
    };
    const pluginA = await startPlugin(respondAfter(250));
    const pluginB = await startPlugin(respondAfter(250));
    const live = await livePid();
    writeSessionFile(dir, { pid: live.pid, port: pluginA.port, fileName: "a.json" });
    writeSessionFile(dir, { pid: live.pid, port: pluginB.port, fileName: "b.json" });
    const fallback = await freePort();

    const started = Date.now();
    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 2000,
      fallbackPort: fallback,
    });

    expect(sessions).toHaveLength(2);
    expect(Date.now() - started).toBeLessThan(1500);
    expect(Math.abs(arrivals[0] - arrivals[1])).toBeLessThan(150);
  });

  it("finishes quickly on a refused port instead of waiting out the OS", async () => {
    const closed = await freePort();
    const live = await livePid();
    writeSessionFile(dir, { pid: live.pid, port: closed });
    const fallback = await freePort();

    const started = Date.now();
    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 300,
      fallbackPort: fallback,
    });

    expect(sessions).toHaveLength(1);
    expect(sessions[0].state).toBe("unknown");
    expect(Date.now() - started).toBeLessThan(1500);
  });

  it("lists an old plugin on the fallback port when no file claims it", async () => {
    const plugin = await startPlugin((request) =>
      request.method === "mcp_session_info" ? methodNotFoundReply() : commandReply()
    );

    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 500,
      fallbackPort: plugin.port,
    });

    expect(sessions).toHaveLength(1);
    expect(sessions[0]).toMatchObject({ id: `port-${plugin.port}`, sessionId: null, port: plugin.port, state: "older-plugin" });
  });

  it("does not add the fallback entry when a file claims that port", async () => {
    const plugin = await startPlugin(() => methodNotFoundReply());
    const live = await livePid();
    const file = writeSessionFile(dir, { pid: live.pid, port: plugin.port });

    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 500,
      fallbackPort: plugin.port,
    });

    expect(sessions).toHaveLength(1);
    expect(sessions[0]).toMatchObject({ sessionId: file.sessionId, state: "unknown" });
  });

  it("lists a session discovered on the fallback port even without a file", async () => {
    const plugin = await startPlugin(() =>
      sessionInfoReply({ sessionId: "99999999-8888-7777-6666-555555555555", pid: 7, port: 0, state: "ready" })
    );

    const sessions = await discoverRevitSessions({
      sessionsDir: dir,
      env: {},
      probeTimeoutMs: 500,
      fallbackPort: plugin.port,
    });

    expect(sessions).toHaveLength(1);
    expect(sessions[0].sessionId).toBe("99999999-8888-7777-6666-555555555555");
  });
});

describe("session list rendering", () => {
  const sessions: RevitSessionInfo[] = [
    {
      id: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      pid: 4120,
      port: 8081,
      revitVersion: "2025",
      activeDocument: "Tower A",
      openDocuments: ["Tower A"],
      state: "ready",
    },
    {
      id: "port-8080",
      sessionId: null,
      pid: null,
      port: 8080,
      revitVersion: null,
      activeDocument: null,
      openDocuments: [],
      state: "older-plugin",
    },
  ];

  it("numbers live sessions and old plugins with their identity", () => {
    const text = formatSessionList(sessions);
    expect(text).toContain("1. Revit 2025, document \"Tower A\", port 8081, pid 4120 - ready - revitSession aaaaaaaa");
    expect(text).toContain("2. older plugin, port 8080 - revitSession port-8080");
  });

  it("marks earlier picks", () => {
    const text = formatSessionList(sessions, new Set(["aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"]));
    expect(text).toContain("(chosen earlier in this server process)");
  });

  it("labels a session for result reporting", () => {
    expect(sessionLabel(sessions[0])).toBe('Revit 2025, document "Tower A", port 8081, pid 4120');
    expect(sessionLabel(sessions[1])).toBe("older plugin, port 8080");
  });
});

describe("session token helper", () => {
  const full: RevitSessionInfo = {
    id: "f2c8cba9-2b1d-4f44-9b79-1b6e10c3d9ee",
    sessionId: "f2c8cba9-2b1d-4f44-9b79-1b6e10c3d9ee",
    pid: 4120,
    port: 8081,
    revitVersion: "2025",
    activeDocument: "Tower A",
    openDocuments: [],
    state: "ready",
  };
  const twin: RevitSessionInfo = {
    ...full,
    id: "f2c8cbaa-9999-4f44-9b79-1b6e10c3d9ee",
    sessionId: "f2c8cbaa-9999-4f44-9b79-1b6e10c3d9ee",
    port: 8082,
  };
  const legacy: RevitSessionInfo = {
    id: "port-8080",
    sessionId: null,
    pid: null,
    port: 8080,
    revitVersion: null,
    activeDocument: null,
    openDocuments: [],
    state: "older-plugin",
  };

  it("displays the first 8 characters and the port token", () => {
    expect(sessionDisplayToken(full)).toBe("f2c8cba9");
    expect(sessionDisplayToken(legacy)).toBe("port-8080");
  });

  it("resolves the full session id case-insensitively", () => {
    const resolved = resolveSessionToken([full, legacy], "F2C8CBA9-2B1D-4F44-9B79-1B6E10C3D9EE");
    expect(resolved.kind).toBe("resolved");
    if (resolved.kind === "resolved") expect(resolved.session).toBe(full);
  });

  it("resolves a unique 8-character prefix", () => {
    const resolved = resolveSessionToken([full, legacy], "f2c8cba9");
    expect(resolved.kind).toBe("resolved");
    if (resolved.kind === "resolved") expect(resolved.session).toBe(full);
  });

  it("reports ambiguity when an 8-character prefix matches several sessions", () => {
    // A third session sharing the "f2c8cba9" prefix makes the 8-char token ambiguous.
    const third: RevitSessionInfo = {
      ...full,
      id: "f2c8cba9-dead-4f44-9b79-1b6e10c3d9ee",
      sessionId: "f2c8cba9-dead-4f44-9b79-1b6e10c3d9ee",
      port: 8083,
    };
    const ambiguous = resolveSessionToken([full, third, legacy], "f2c8cba9");
    expect(ambiguous.kind).toBe("ambiguous");
    if (ambiguous.kind === "ambiguous") {
      expect(ambiguous.matches).toEqual([full, third]);
      expect(ambiguous.token).toBe("f2c8cba9");
    }

    // The full id always resolves unambiguously.
    const exact = resolveSessionToken([full, third, legacy], "f2c8cba9-dead-4f44-9b79-1b6e10c3d9ee");
    expect(exact.kind).toBe("resolved");
    if (exact.kind === "resolved") expect(exact.session).toBe(third);
  });
});

describe("RevitSessionGate selection rules", () => {
  const s1: RevitSessionInfo = {
    id: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
    sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
    pid: 4120,
    port: 8081,
    revitVersion: "2025",
    activeDocument: "Tower A",
    openDocuments: ["Tower A"],
    state: "ready",
  };
  const s2: RevitSessionInfo = {
    id: "11111111-2222-3333-4444-555555555555",
    sessionId: "11111111-2222-3333-4444-555555555555",
    pid: 5100,
    port: 8082,
    revitVersion: "2025",
    activeDocument: "Tower B",
    openDocuments: ["Tower B"],
    state: "busy",
  };
  const legacy: RevitSessionInfo = {
    id: "port-8080",
    sessionId: null,
    pid: null,
    port: 8080,
    revitVersion: null,
    activeDocument: null,
    openDocuments: [],
    state: "older-plugin",
  };

  const accept = (id: string) =>
    vi.fn(async (_request: ElicitRequestFormParams) => ({
      action: "accept" as const,
      content: { revitSession: id },
    }));

  const decline = () =>
    vi.fn(async (_request: ElicitRequestFormParams) => ({ action: "decline" as const }));

  it("runs on the fixed env target without discovery when REVIT_PORT is set", async () => {
    const discover = vi.fn(async () => [s1]);
    const gate = new RevitSessionGate({ discover, env: { REVIT_PORT: "8123" } });

    const resolution = await gate.resolveCall(undefined, decline());
    expect(resolution).toEqual({ kind: "run", target: { host: "localhost", port: 8123 }, reportSession: null });
    expect(discover).not.toHaveBeenCalled();
    expect(await gate.listSessions()).toEqual([]);
  });

  it("keeps today's localhost:8080 path with no sessions", async () => {
    const gate = new RevitSessionGate({ discover: async () => [], env: {} });
    const resolution = await gate.resolveCall(undefined, decline());
    expect(resolution).toEqual({ kind: "run", target: { host: "localhost", port: 8080 }, reportSession: null });
  });

  it("blocks with a clear message when revitSession is given but no sessions exist", async () => {
    const gate = new RevitSessionGate({ discover: async () => [], env: {} });
    const resolution = await gate.resolveCall("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", decline());
    expect(resolution.kind).toBe("blocked");
    if (resolution.kind === "blocked") {
      expect(resolution.text).toContain("closed and no Revit is open");
      expect(resolution.text).toContain("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
      expect(resolution.text).not.toContain("localhost:8080");
    }
  });

  it("runs on the single session without a dialog", async () => {
    const elicit = decline();
    const gate = new RevitSessionGate({ discover: async () => [s1], env: {} });
    const resolution = await gate.resolveCall(undefined, elicit);
    expect(resolution).toEqual({
      kind: "run",
      target: { host: "127.0.0.1", port: 8081, sessionId: s1.sessionId },
      reportSession: null,
    });
    expect(elicit).not.toHaveBeenCalled();
  });

  it("runs on an explicitly requested session even when only one is open", async () => {
    const gate = new RevitSessionGate({ discover: async () => [s1], env: {} });
    const resolution = await gate.resolveCall(s1.id, decline());
    expect(resolution).toMatchObject({ kind: "run", reportSession: s1 });
  });

  it("refuses a revitSession that matches no live session, even with one open", async () => {
    const gate = new RevitSessionGate({ discover: async () => [s1], env: {} });
    const resolution = await gate.resolveCall("00000000-0000-0000-0000-000000000000", decline());
    expect(resolution.kind).toBe("blocked");
    if (resolution.kind === "blocked") {
      expect(resolution.text).toContain("does not match any live Revit session");
      expect(resolution.text).toContain("revitSession aaaaaaaa");
      expect(resolution.text).toContain("never switches to another Revit");
    }
  });

  it("resolves a unique 8-character token", async () => {
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });
    const resolution = await gate.resolveCall("11111111", decline());
    expect(resolution).toEqual({
      kind: "run",
      target: { host: "127.0.0.1", port: 8082, sessionId: s2.sessionId },
      reportSession: s2,
    });
  });

  it("blocks an ambiguous 8-character token", async () => {
    const twin: RevitSessionInfo = {
      ...s2,
      id: "aaaaaaaacccc-dddd-eeee-ffff-000000000000",
      sessionId: "aaaaaaaacccc-dddd-eeee-ffff-000000000000",
      port: 8083,
    };
    const gate = new RevitSessionGate({ discover: async () => [s1, twin], env: {} });
    const resolution = await gate.resolveCall("aaaaaaaa", decline());
    expect(resolution.kind).toBe("blocked");
    if (resolution.kind === "blocked") {
      expect(resolution.text).toContain("matches 2 Revit sessions");
      expect(resolution.text).toContain("full");
      expect(resolution.text).toContain("Nothing ran");
    }
  });

  it("blocks a shorter-than-8 unique prefix", async () => {
    const gate = new RevitSessionGate({ discover: async () => [s1], env: {} });
    const resolution = await gate.resolveCall("aaaaaaa", decline());
    expect(resolution.kind).toBe("blocked");
    if (resolution.kind === "blocked") {
      expect(resolution.text).toContain("does not match any live Revit session");
    }
  });

  it("accepts the old-plugin token port-8080 and rejects the old legacy- prefix", async () => {
    const gate = new RevitSessionGate({ discover: async () => [legacy], env: {} });
    const ok = await gate.resolveCall("port-8080", decline());
    expect(ok).toEqual({
      kind: "run",
      target: { host: "127.0.0.1", port: 8080 },
      reportSession: legacy,
    });

    const stale = await gate.resolveCall("legacy-8080", decline());
    expect(stale.kind).toBe("blocked");
  });

  it("runs the current call on the picker's choice and remembers the pick", async () => {
    const elicit = accept("11111111");
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });

    const resolution = await gate.resolveCall(undefined, elicit);
    expect(resolution).toEqual({
      kind: "run",
      target: { host: "127.0.0.1", port: 8082, sessionId: s2.sessionId },
      reportSession: s2,
    });
    const request = (elicit as ReturnType<typeof vi.fn>).mock.calls[0][0];
    expect(request.requestedSchema.properties.revitSession.enum).toEqual(["aaaaaaaa", "11111111"]);
    expect(request.requestedSchema.properties.revitSession.enumNames).toEqual([
      'Revit 2025, document "Tower A", port 8081, pid 4120 — Ready',
      'Revit 2025, document "Tower B", port 8082, pid 5100 — Busy',
    ]);
    expect(request.requestedSchema.required).toEqual(["revitSession"]);
  });

  it("labels ready, busy and unknown sessions in the picker", async () => {
    const unknown: RevitSessionInfo = { ...s2, id: "22222222-2222-3333-4444-555555555555", sessionId: "22222222-2222-3333-4444-555555555555", state: "unknown" };
    const elicit = accept("aaaaaaaa");
    const gate = new RevitSessionGate({ discover: async () => [s1, s2, unknown], env: {} });

    await gate.resolveCall(undefined, elicit);

    const request = (elicit as ReturnType<typeof vi.fn>).mock.calls[0][0];
    expect(request.requestedSchema.properties.revitSession.enumNames).toEqual([
      'Revit 2025, document "Tower A", port 8081, pid 4120 — Ready',
      'Revit 2025, document "Tower B", port 8082, pid 5100 — Busy',
      'Revit 2025, document "Tower B", port 8082, pid 5100 — Unknown',
    ]);
  });

  it("opens the picker again when every previously picked session is gone", async () => {
    const discover = vi.fn()
      .mockResolvedValueOnce([s1, s2])
      .mockResolvedValueOnce([s2, { ...s1, id: "33333333-2222-3333-4444-555555555555", sessionId: "33333333-2222-3333-4444-555555555555", port: 8083 }]);
    const gate = new RevitSessionGate({ discover, env: {} });

    await gate.resolveCall(s1.id, decline());
    const elicit = accept("11111111");
    const resolution = await gate.resolveCall(undefined, elicit);

    expect(elicit).toHaveBeenCalledOnce();
    expect(resolution).toMatchObject({ kind: "run", reportSession: s2 });
  });

  it("blocks and lists sessions when the picker is declined", async () => {
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });
    const resolution = await gate.resolveCall(undefined, decline());
    expect(resolution.kind).toBe("blocked");
    if (resolution.kind === "blocked") {
      expect(resolution.text).toContain("1.");
      expect(resolution.text).toContain("2.");
      expect(resolution.text).toContain("Nothing ran");
    }
  });

  it("blocks when elicitation is unavailable or throws", async () => {
    const elicit: ElicitFn = vi.fn(async () => {
      throw new Error("Client does not support form elicitation.");
    });
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });
    const resolution = await gate.resolveCall(undefined, elicit);
    expect(resolution.kind).toBe("blocked");
  });

  it("does not open a second picker once a pick exists in this process", async () => {
    const elicit = accept(s1.id);
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });
    await gate.resolveCall(undefined, elicit);

    const second = decline();
    const resolution = await gate.resolveCall(undefined, second);
    expect(second).not.toHaveBeenCalled();
    expect(resolution.kind).toBe("blocked");
    if (resolution.kind === "blocked") {
      expect(resolution.text).toContain("already chosen earlier in this server process");
      expect(resolution.text).toContain("(chosen earlier in this server process)");
    }
  });

  it("runs without a dialog when revitSession is passed explicitly", async () => {
    const elicit = decline();
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });
    const resolution = await gate.resolveCall(s2.id, elicit);
    expect(resolution).toMatchObject({ kind: "run", target: { port: 8082 } });
    expect(elicit).not.toHaveBeenCalled();
  });

  it("reuses one discovery within the TTL and refreshes it for listing", async () => {
    const discover = vi.fn(async () => [s1]);
    const gate = new RevitSessionGate({ discover, env: {}, discoveryTtlMs: 60_000 });
    await gate.resolveCall(undefined, decline());
    await gate.resolveCall(s1.id, decline());
    expect(discover).toHaveBeenCalledTimes(1);
    await gate.listSessions();
    expect(discover).toHaveBeenCalledTimes(2);
  });

  it("re-discovers when a given token is not found in the cache", async () => {
    const discover = vi.fn()
      .mockResolvedValueOnce([s1])
      .mockResolvedValueOnce([s1, s2]);
    const gate = new RevitSessionGate({ discover, env: {}, discoveryTtlMs: 60_000 });
    await gate.resolveCall(undefined, decline());
    expect(discover).toHaveBeenCalledTimes(1);
    const resolution = await gate.resolveCall(s2.id, decline());
    expect(discover).toHaveBeenCalledTimes(2);
    expect(resolution).toMatchObject({ kind: "run", target: { port: 8082 } });
  });

  it("does not use cache for calls without revitSession", async () => {
    const discover = vi.fn()
      .mockResolvedValueOnce([s1])
      .mockResolvedValueOnce([s1]);
    const gate = new RevitSessionGate({ discover, env: {}, discoveryTtlMs: 60_000 });
    await gate.resolveCall(undefined, decline());
    await gate.resolveCall(undefined, decline());
    expect(discover).toHaveBeenCalledTimes(2);
  });

  it("blocks concurrent calls without id while a picker is open", async () => {
    let releasePicker!: () => void;
    const slowElicit: ElicitFn = vi.fn(
      () =>
        new Promise((resolve) => {
          releasePicker = () => resolve({ action: "decline" as const });
        })
    );
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });

    const pickerCall = gate.resolveCall(undefined, slowElicit);
    await new Promise((r) => setTimeout(r, 10));

    const concurrent = await gate.resolveCall(undefined, decline());
    expect(concurrent.kind).toBe("blocked");
    if (concurrent.kind === "blocked") {
      expect(concurrent.text).toContain("picker is already open");
    }
    releasePicker();
    await pickerCall;
  });

  it("selects a session by id and reports it", async () => {
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });
    const outcome = await gate.selectSession(s2.id, decline());
    expect(outcome.isError).toBe(false);
    expect(outcome.text).toContain('revitSession "11111111"');

    const later = await gate.resolveCall(undefined, decline());
    expect(later.kind).toBe("blocked");
  });

  it("selects through the picker when no id is given", async () => {
    const elicit = accept(s2.id);
    const gate = new RevitSessionGate({ discover: async () => [s1, s2], env: {} });
    const outcome = await gate.selectSession(undefined, elicit);
    expect(outcome.isError).toBe(false);
    expect(outcome.text).toContain("Tower B");
  });

  it("reports a gone session from select with the list", async () => {
    const gate = new RevitSessionGate({ discover: async () => [s1], env: {} });
    const outcome = await gate.selectSession(s2.id, decline());
    expect(outcome.isError).toBe(true);
    expect(outcome.text).toContain("does not match any live Revit session");
  });

  it("runs on a legacy old-plugin session selected explicitly", async () => {
    const gate = new RevitSessionGate({ discover: async () => [legacy, s1], env: {} });
    const resolution = await gate.resolveCall("port-8080", decline());
    expect(resolution).toEqual({
      kind: "run",
      target: { host: "127.0.0.1", port: 8080 },
      reportSession: legacy,
    });
  });
});

describe("ToolCatalog session routing", () => {
  it("injects the central revitSession parameter into Revit tools only", async () => {
    const { server, getTool } = createFakeMcpServer();
    const router = {
      resolveCall: vi.fn(async () => ({ kind: "run" as const, target: { host: "localhost", port: 8080 }, reportSession: null })),
      listSessions: async () => [],
      selectSession: async () => ({ isError: true, text: "" }),
    };
    const catalog = new ToolCatalog(server, { router });
    const capturing = catalog.capturingServer();

    capturing.tool(
      "get_beam_register_data",
      "Return register-ready beam data.",
      { limit: z.number().int().optional().default(100) },
      async (args) => ({ content: [{ type: "text", text: JSON.stringify(args) }] })
    );
    capturing.tool("get_server_version", "Local version.", {}, async () => ({
      content: [{ type: "text", text: "1.0" }],
    }));

    expect("revitSession" in getTool("get_beam_register_data").shape).toBe(true);
    expect("revitSession" in getTool("get_server_version").shape).toBe(false);

    const response = await getTool("get_beam_register_data").invoke({ limit: 5, revitSession: "abc" });
    expect(JSON.parse(response.content[0].text)).toEqual({ limit: 5 });
    expect(router.resolveCall).toHaveBeenCalledWith("abc", expect.any(Function));
  });

  it("returns the blocked message and runs nothing when no session can be chosen", async () => {
    const { server, getTool } = createFakeMcpServer();
    const handler = vi.fn(async () => ({ content: [{ type: "text", text: "ran" }] }));
    const router = {
      resolveCall: async () => ({ kind: "blocked" as const, text: "Several Revit sessions are open. Nothing ran." }),
      listSessions: async () => [],
      selectSession: async () => ({ isError: true, text: "" }),
    };
    const catalog = new ToolCatalog(server, { router });
    catalog.capturingServer().tool("create_beams", "Create beams.", {}, handler);

    const response = await getTool("create_beams").invoke({});
    expect(response.isError).toBe(true);
    expect(response.content[0].text).toContain("Nothing ran");
    expect(handler).not.toHaveBeenCalled();
  });

  it("runs the handler on the resolved target and names the Revit used", async () => {
    const { server, getTool } = createFakeMcpServer();
    const session: RevitSessionInfo = {
      id: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
      pid: 4120,
      port: 8081,
      revitVersion: "2025",
      activeDocument: "Tower A",
      openDocuments: [],
      state: "ready",
    };
    const router = {
      resolveCall: async () => ({
        kind: "run" as const,
        target: { host: "localhost", port: 8081, sessionId: session.sessionId },
        reportSession: session,
      }),
      listSessions: async () => [session],
      selectSession: async () => ({ isError: true, text: "" }),
    };
    const catalog = new ToolCatalog(server, { router });
    catalog.capturingServer().tool("get_document_info", "Get document info.", {}, async () => ({
      content: [{ type: "text", text: JSON.stringify(currentRevitTarget()) }],
    }));

    const response = await getTool("get_document_info").invoke({});
    expect(JSON.parse(response.content[0].text)).toEqual({
      host: "localhost",
      port: 8081,
      sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
    });
    expect(response.content[1].text).toContain("Revit used: Revit 2025, document \"Tower A\", port 8081, pid 4120");
    expect(response.content[1].text).toContain("revitSession aaaaaaaa");
    expect(response.content[1].text).toContain('Pass revitSession "aaaaaaaa"');
  });

  it("keeps HTTP requests on their bound target without session routing", async () => {
    const { server, getTool } = createFakeMcpServer();
    const router = {
      resolveCall: vi.fn(async () => ({ kind: "run" as const, target: { host: "localhost", port: 8080 }, reportSession: null })),
      listSessions: async () => [],
      selectSession: async () => ({ isError: true, text: "" }),
    };
    const catalog = new ToolCatalog(server, { router });
    catalog.capturingServer().tool("say_hello", "Say hello.", {}, async (args) => ({
      content: [{ type: "text", text: JSON.stringify({ args, target: currentRevitTarget() }) }],
    }));

    const response = await runWithRevitTarget({ host: "10.0.0.5", port: 9999 }, () =>
      getTool("say_hello").invoke({ revitSession: "abc" })
    );
    const parsed = JSON.parse(response.content[0].text);
    expect(parsed.args).toEqual({});
    expect(parsed.target).toEqual({ host: "10.0.0.5", port: 9999 });
    expect(router.resolveCall).not.toHaveBeenCalled();
  });
});

describe("session tool facades", () => {
  const session: RevitSessionInfo = {
    id: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
    sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
    pid: 4120,
    port: 8081,
    revitVersion: "2025",
    activeDocument: "Tower A",
    openDocuments: ["Tower A"],
    state: "ready",
  };

  function stubRouter(overrides: Partial<Record<"listSessions" | "selectSession", unknown>> = {}) {
    return {
      resolveCall: async () => ({ kind: "run" as const, target: { host: "localhost", port: 8080 }, reportSession: null }),
      listSessions: (overrides.listSessions ?? (async () => [session])) as () => Promise<RevitSessionInfo[]>,
      selectSession: (overrides.selectSession ??
        (async (id: string | undefined) =>
          id
            ? { isError: false, text: `Selected Revit 2025 (revitSession "${id}").` }
            : { isError: true, text: "Several Revit sessions are open." })) as (
        id: string | undefined,
        elicit: never
      ) => Promise<{ isError: boolean; text: string }>,
    };
  }

  it("list_revit_sessions reports the discovered sessions and how to use them", async () => {
    const { server, getTool } = createFakeMcpServer();
    registerRevitSessionTools(server, stubRouter());

    const response = await getTool("list_revit_sessions").invoke({});
    const body = JSON.parse(response.content[0].text);
    expect(body).toEqual({
      sessions: [
        {
          revitSession: "aaaaaaaa",
          sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
          revitVersion: "2025",
          activeDocument: "Tower A",
          openDocuments: ["Tower A"],
          port: 8081,
          pid: 4120,
          state: "ready",
        },
      ],
      count: 1,
      hint: expect.stringContaining("revitSession"),
    });
  });

  it("select_revit_session returns the router outcome, flagging failures as errors", async () => {
    const { server, getTool } = createFakeMcpServer();
    registerRevitSessionTools(server, stubRouter());

    const picked = await getTool("select_revit_session").invoke({ sessionId: "abc" });
    expect(picked.isError).toBeUndefined();
    expect(picked.content[0].text).toContain('revitSession "abc"');

    const blocked = await getTool("select_revit_session").invoke({});
    expect(blocked.isError).toBe(true);
    expect(blocked.content[0].text).toContain("Several Revit sessions are open.");
  });
});

describe("end-to-end selection over fake plugins", () => {
  it("routes a picked session, sends identity on the wire, and blocks until chosen", async () => {
    const dir = makeSessionsDir();
    const guid1 = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    const guid2 = "11111111-2222-3333-4444-555555555555";
    const pid1 = startLivePid();
    const pid2 = startLivePid();
    const respond = (guid: string, pid: number) => (request: Record<string, unknown>) =>
      request.method === "mcp_session_info"
        ? sessionInfoReply({ sessionId: guid, pid, state: "ready", revitVersion: "2026", activeDocument: guid === guid1 ? "Tower A" : "Tower B" })
        : commandReply();
    const plugin1 = await startFakePlugin(respond(guid1, pid1.pid));
    const plugin2 = await startFakePlugin(respond(guid2, pid2.pid));
    const fallback = await freePort();
    try {
      writeSessionFile(dir, { sessionId: guid1, pid: pid1.pid, port: plugin1.port, activeDocument: "Tower A", openDocuments: ["Tower A"] });
      writeSessionFile(dir, { sessionId: guid2, pid: pid2.pid, port: plugin2.port, activeDocument: "Tower B", openDocuments: ["Tower B"] });

      const { server, getTool } = createFakeMcpServer();
      const gate = new RevitSessionGate({ sessionsDir: dir, env: {}, probeTimeoutMs: 500, fallbackPort: fallback });
      const catalog = new ToolCatalog(server, { router: gate });
      catalog.capturingServer().tool("get_document_info", "Get document info.", {}, async () => {
        const response = await withRevitConnection((client) => client.sendCommand("get_document_info", {}));
        return {
          content: [{ type: "text", text: JSON.stringify({ response, target: currentRevitTarget() }) }],
        };
      });

      // No elicitation support on the fake server: first call falls back to the chat list.
      const blocked = await getTool("get_document_info").invoke({});
      expect(blocked.isError).toBe(true);
      expect(blocked.content[0].text).toContain("Several Revit sessions are open");
      expect(plugin1.requests.filter((r) => r.method === "get_document_info")).toHaveLength(0);

      // Explicit choice: the call runs on that Revit, with identity on the wire.
      const run = await getTool("get_document_info").invoke({ revitSession: guid2 });
      const runBody = JSON.parse(run.content[0].text);
      expect(runBody.response).toEqual({ Success: true, Message: "done" });
      expect(runBody.target).toEqual({ host: "127.0.0.1", port: plugin2.port, sessionId: guid2 });
      expect(run.content[1].text).toContain("Tower B");
      const command = plugin2.requests.find((r) => r.method === "get_document_info");
      expect(command).toBeDefined();
      expect(command).toMatchObject({ sessionId: guid2, jsonrpc: "2.0" });
      expect(typeof command!.timeoutMs).toBe("number");
      expect(plugin1.requests.find((r) => r.method === "get_document_info")).toBeUndefined();

      // A later call without revitSession never silently reuses the pick.
      const again = await getTool("get_document_info").invoke({});
      expect(again.isError).toBe(true);
      expect(again.content[0].text).toContain("already chosen earlier in this server process");
    } finally {
      await plugin1.close();
      await plugin2.close();
      pid1.stop();
      pid2.stop();
      fs.rmSync(dir, { recursive: true, force: true });
    }
  });
});
