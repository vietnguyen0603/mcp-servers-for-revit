import * as net from "net";
import { describe, expect, it } from "vitest";
import { withRevitConnection } from "../src/utils/ConnectionManager.js";
import { RevitClientConnection } from "../src/utils/SocketClient.js";
import { runWithRevitTarget } from "../src/utils/revitTarget.js";

interface FakePlugin {
  port: number;
  requests: Array<Record<string, unknown>>;
  arrivals: number[];
  close: () => Promise<void>;
  openSockets: () => number;
  closedSockets: () => number;
  maxConcurrent: () => number;
}

function startFakePlugin(
  respond: (request: Record<string, unknown>) => unknown,
  delayMs = 0
): Promise<FakePlugin> {
  const requests: Array<Record<string, unknown>> = [];
  const arrivals: number[] = [];
  let concurrent = 0;
  let maxConcurrent = 0;
  let open = 0;
  let closed = 0;
  const activeSockets = new Set<net.Socket>();
  const server = net.createServer((socket) => {
    activeSockets.add(socket);
    socket.on("close", () => activeSockets.delete(socket));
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
      arrivals.push(Date.now());
      requests.push(parsed);
      setTimeout(() => {
        const reply = respond(parsed);
        if (reply !== null && reply !== undefined) {
          socket.write(JSON.stringify({ ...(reply as object), id: parsed.id }));
        }
      }, delayMs);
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
        arrivals,
        close: () =>
          new Promise<void>((done) => {
            for (const s of activeSockets) s.destroy();
            activeSockets.clear();
            server.close(() => done());
          }),
        openSockets: () => open,
        closedSockets: () => closed,
        maxConcurrent: () => maxConcurrent,
      });
    });
  });
}

const okReply = () => ({ jsonrpc: "2.0", result: { Success: true } });

describe("RevitClientConnection session wire", () => {
  it("carries sessionId and timeoutMs as top-level fields for a discovered session", async () => {
    const plugin = await startFakePlugin(okReply);
    try {
      const client = new RevitClientConnection("127.0.0.1", plugin.port, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
      const result = await client.sendCommand("create_beam", { level: "L1" }, 45_000);
      expect(result).toEqual({ Success: true });
      expect(plugin.requests[0]).toMatchObject({
        jsonrpc: "2.0",
        method: "create_beam",
        params: { level: "L1" },
        sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
        timeoutMs: 44_000,
      });
      client.disconnect();
    } finally {
      await plugin.close();
    }
  });

  it("keeps today's wire format without a session", async () => {
    const plugin = await startFakePlugin(okReply);
    try {
      const client = new RevitClientConnection("127.0.0.1", plugin.port);
      await client.sendCommand("create_beam", {});
      expect(plugin.requests[0]).not.toHaveProperty("sessionId");
      expect(plugin.requests[0]).not.toHaveProperty("timeoutMs");
      client.disconnect();
    } finally {
      await plugin.close();
    }
  });

  it("preserves a Vietnamese response split inside a UTF-8 character", async () => {
    const server = net.createServer((socket) => {
      socket.once("data", (data) => {
        const request = JSON.parse(data.toString()) as { id: string };
        const response = Buffer.from(JSON.stringify({ jsonrpc: "2.0", id: request.id, result: { Message: "Đã xử lý" } }));
        const splitAt = response.indexOf(Buffer.from("Đ")) + 1;
        socket.write(response.subarray(0, splitAt));
        socket.write(response.subarray(splitAt));
      });
    });
    await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
    const port = (server.address() as net.AddressInfo).port;
    const client = new RevitClientConnection("127.0.0.1", port);
    try {
      await expect(client.sendCommand("get_document_info", {})).resolves.toEqual({ Message: "Đã xử lý" });
    } finally {
      client.disconnect();
      await new Promise<void>((resolve) => server.close(() => resolve()));
    }
  });

  it("destroys the socket on a command timeout so the plugin can drop a queued call", async () => {
    const plugin = await startFakePlugin(() => null);
    try {
      const client = new RevitClientConnection("127.0.0.1", plugin.port, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
      const error = await client.sendCommand("slow_command", {}, 200).then(
        () => null,
        (err: Error) => err.message
      );
      expect(client.socket.destroyed).toBe(true);
      expect(error).toContain("timed out");
      expect(error).toContain("unknown");
      expect(error).not.toContain("not started");
      await new Promise((resolve) => setTimeout(resolve, 100));
      expect(plugin.closedSockets()).toBe(1);
    } finally {
      await plugin.close();
    }
  });

  it("reports unknown result when the connection closes after a command was sent", async () => {
    const plugin = await startFakePlugin(() => null, 0);
    const client = new RevitClientConnection("127.0.0.1", plugin.port, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    const errorPromise = client.sendCommand("do_something", {}, 60_000).then(
      () => null,
      (err: Error) => err.message
    );
    await new Promise((r) => setTimeout(r, 50));
    await plugin.close();
    const error = await errorPromise;
    expect(error).not.toBeNull();
    expect(error).toContain("unknown");
    expect(error).not.toContain("not started");
    client.disconnect();
  }, 10_000);

  it("explains error -32001 as a session mismatch where nothing ran", async () => {
    const plugin = await startFakePlugin(() => ({
      jsonrpc: "2.0",
      error: {
        code: -32001,
        message: "Revit session mismatch",
        data: {
          expectedSessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
          actualSessionId: "11111111-2222-3333-4444-555555555555",
        },
      },
    }));
    const client = new RevitClientConnection("127.0.0.1", plugin.port, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    try {
      const message = await client.sendCommand("create_beam", {}).then(
        () => "resolved",
        (error: Error) => error.message
      );
      expect(message).toContain("Revit session mismatch");
      expect(message).toContain("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
      expect(message).toContain("11111111-2222-3333-4444-555555555555");
      expect(message).toContain("not started");
      expect(message).toContain("Do not retry on another Revit");
      expect(message).toContain("list_revit_sessions");
    } finally {
      client.disconnect();
      await plugin.close();
    }
  });

  it("explains error -32002 as busy and safe to retry", async () => {
    const plugin = await startFakePlugin(() => ({
      jsonrpc: "2.0",
      error: { code: -32002, message: "Revit is busy; the call was not started" },
    }));
    const client = new RevitClientConnection("127.0.0.1", plugin.port, "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    try {
      const message = await client.sendCommand("create_beam", {}).then(
        () => "resolved",
        (error: Error) => error.message
      );
      expect(message).toContain("busy");
      expect(message).toContain("not started");
      expect(message).toContain("safe to retry");
    } finally {
      client.disconnect();
      await plugin.close();
    }
  });
});

describe("connection queue identity", () => {
  it("serializes calls for the same session on one port", async () => {
    const plugin = await startFakePlugin(okReply, 150);
    try {
      const target = { host: "127.0.0.1", port: plugin.port, sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" };
      const one = runWithRevitTarget(target, () => withRevitConnection((client) => client.sendCommand("a", {})));
      const two = runWithRevitTarget(target, () => withRevitConnection((client) => client.sendCommand("b", {})));
      await Promise.all([one, two]);
      expect(plugin.requests.map((request) => request.method)).toEqual(["a", "b"]);
      // The second call only starts after the first Revit command finished.
      expect(plugin.arrivals[1] - plugin.arrivals[0]).toBeGreaterThanOrEqual(100);
    } finally {
      await plugin.close();
    }
  });

  it("lets two different sessions on the same port run concurrently", async () => {
    const plugin = await startFakePlugin(okReply, 150);
    try {
      const one = runWithRevitTarget(
        { host: "127.0.0.1", port: plugin.port, sessionId: "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" },
        () => withRevitConnection((client) => client.sendCommand("a", {}))
      );
      const two = runWithRevitTarget(
        { host: "127.0.0.1", port: plugin.port, sessionId: "11111111-2222-3333-4444-555555555555" },
        () => withRevitConnection((client) => client.sendCommand("b", {}))
      );
      await Promise.all([one, two]);
      expect(plugin.maxConcurrent()).toBe(2);
      expect(plugin.arrivals[1] - plugin.arrivals[0]).toBeLessThan(100);
    } finally {
      await plugin.close();
    }
  });
});
