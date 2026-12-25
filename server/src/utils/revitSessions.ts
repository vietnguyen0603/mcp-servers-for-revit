import * as fs from "fs";
import * as net from "net";
import * as path from "path";

export const PROBE_TIMEOUT_MS = 500;

export const LEGACY_FALLBACK_PORT = 8080;

export type RevitSessionState = "ready" | "busy" | "unknown" | "older-plugin";

export interface RevitSessionInfo {
  id: string;
  sessionId: string | null;
  pid: number | null;
  port: number;
  revitVersion: string | null;
  activeDocument: string | null;
  openDocuments: string[];
  state: RevitSessionState;
}

interface SessionFile {
  sessionId: string;
  pid: number;
  processStartUtc: string;
  port: number;
  revitVersion: string;
  pluginVersion?: string;
  activeDocument: string | null;
  openDocuments: string[];
  updatedUtc: string;
}

const GUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const MAX_SESSION_FILES = 64;
const MAX_PROBE_BUFFER = 64 * 1024;

/** `%LOCALAPPDATA%\revit-mcp\sessions`, overridable for tests and unusual setups. */
export function resolveSessionsDir(env: NodeJS.ProcessEnv = process.env): string | null {
  const override = env.REVIT_MCP_SESSIONS_DIR?.trim();
  if (override) return override;
  const localAppData = env.LOCALAPPDATA?.trim();
  return localAppData ? path.join(localAppData, "revit-mcp", "sessions") : null;
}

function isFiniteIso(value: unknown): value is string {
  if (typeof value !== "string" || value.length === 0 || value.length > 64) return false;
  return Number.isFinite(Date.parse(value));
}

function parseSessionFile(raw: unknown): SessionFile | null {
  if (typeof raw !== "object" || raw === null) return null;
  const value = raw as Record<string, unknown>;
  if (value.schema !== 1) return null;
  if (typeof value.sessionId !== "string" || !GUID_RE.test(value.sessionId)) return null;
  const pid = value.pid;
  if (typeof pid !== "number" || !Number.isSafeInteger(pid) || pid < 1) return null;
  if (!isFiniteIso(value.processStartUtc)) return null;
  const port = value.port;
  if (typeof port !== "number" || !Number.isSafeInteger(port) || port < 1 || port > 65535) return null;
  if (typeof value.revitVersion !== "string" || value.revitVersion.length === 0 || value.revitVersion.length > 32) {
    return null;
  }
  const activeDocument =
    value.activeDocument === null || value.activeDocument === undefined
      ? null
      : typeof value.activeDocument === "string" && value.activeDocument.length <= 512
        ? value.activeDocument
        : null;
  if (activeDocument === null && value.activeDocument !== null && value.activeDocument !== undefined) return null;
  const openDocuments = Array.isArray(value.openDocuments)
    ? value.openDocuments.filter(
        (item): item is string => typeof item === "string" && item.length > 0 && item.length <= 512
      )
    : [];
  if (openDocuments.length > 128) return null;
  if (!isFiniteIso(value.updatedUtc)) return null;
  if (value.pluginVersion !== undefined && typeof value.pluginVersion !== "string") return null;

  return {
    sessionId: value.sessionId,
    pid,
    processStartUtc: value.processStartUtc,
    port,
    revitVersion: value.revitVersion,
    pluginVersion: value.pluginVersion,
    activeDocument,
    openDocuments,
    updatedUtc: value.updatedUtc,
  };
}

/** A PID check with signal 0: ESRCH means dead; EPERM still means alive. */
export function isPidAlive(pid: number): boolean {
  try {
    process.kill(pid, 0);
    return true;
  } catch (error) {
    return (error as NodeJS.ErrnoException).code !== "ESRCH";
  }
}

export type ProbeOutcome =
  | { kind: "info"; session: Partial<SessionFile> & { sessionId: string; state: "ready" | "busy" } }
  | { kind: "method-not-found" }
  | { kind: "no-answer" };

export function probeSessionInfo(
  host: string,
  port: number,
  timeoutMs: number = PROBE_TIMEOUT_MS
): Promise<ProbeOutcome> {
  return new Promise((resolve) => {
    let settled = false;
    let buffer = "";
    let probeId = "probe-";
    probeId += Math.random().toString(16).substring(2, 10);

    const socket = new net.Socket();
    socket.setEncoding("utf8");
    const finish = (outcome: ProbeOutcome) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      socket.destroy();
      resolve(outcome);
    };

    const timer = setTimeout(() => finish({ kind: "no-answer" }), timeoutMs);

    socket.on("connect", () => {
      socket.write(JSON.stringify({ jsonrpc: "2.0", id: probeId, method: "mcp_session_info", params: {} }));
    });
    socket.on("data", (data) => {
      buffer += typeof data === "string" ? data : data.toString("utf8");
      if (buffer.length > MAX_PROBE_BUFFER) {
        finish({ kind: "no-answer" });
        return;
      }
      let response: unknown;
      try {
        response = JSON.parse(buffer);
      } catch {
        return;
      }
      finish(interpretProbeResponse(response));
    });
    socket.on("error", () => finish({ kind: "no-answer" }));
    socket.on("close", () => finish({ kind: "no-answer" }));

    try {
      socket.connect(port, host);
    } catch {
      finish({ kind: "no-answer" });
    }
  });
}

function interpretProbeResponse(response: unknown): ProbeOutcome {
  if (typeof response !== "object" || response === null) return { kind: "no-answer" };
  const value = response as Record<string, unknown>;
  if (value.error) {
    const code = (value.error as { code?: unknown }).code;
    return code === -32601 ? { kind: "method-not-found" } : { kind: "no-answer" };
  }
  const session = value.result && typeof value.result === "object"
    ? (value.result as Record<string, unknown>).session
    : undefined;
  if (typeof session !== "object" || session === null) return { kind: "no-answer" };

  const raw = session as Record<string, unknown>;
  if (typeof raw.sessionId !== "string" || !GUID_RE.test(raw.sessionId)) return { kind: "no-answer" };
  if (raw.state !== "ready" && raw.state !== "busy") return { kind: "no-answer" };
  const parsed: Partial<SessionFile> & { sessionId: string; state: "ready" | "busy" } = {
    sessionId: raw.sessionId,
    state: raw.state,
  };
  if (typeof raw.pid === "number" && Number.isSafeInteger(raw.pid) && raw.pid >= 1) parsed.pid = raw.pid;
  if (typeof raw.port === "number" && Number.isSafeInteger(raw.port) && raw.port >= 1 && raw.port <= 65535) {
    parsed.port = raw.port;
  }
  if (typeof raw.revitVersion === "string" && raw.revitVersion.length > 0 && raw.revitVersion.length <= 32) {
    parsed.revitVersion = raw.revitVersion;
  }
  if (typeof raw.activeDocument === "string" && raw.activeDocument.length <= 512) {
    parsed.activeDocument = raw.activeDocument;
  }
  if (Array.isArray(raw.openDocuments)) {
    parsed.openDocuments = raw.openDocuments.filter(
      (item): item is string => typeof item === "string" && item.length > 0 && item.length <= 512
    );
  }
  return { kind: "info", session: parsed };
}

export interface DiscoveryOptions {
  env?: NodeJS.ProcessEnv;
  sessionsDir?: string | null;
  probeTimeoutMs?: number;
  /** Port probed for old plugins when no session file claims it. Default 8080. */
  fallbackPort?: number;
}

/**
 * Discover every live Revit session: validate session files, check their PIDs,
 * then confirm all candidates in parallel with `mcp_session_info`. The probe
 * response is the authority for identity (it defeats stale files and PID
 * reuse); the file fills in what the probe omits and keeps the session listed
 * with state "unknown" when the probe gets no answer.
 */
export async function discoverRevitSessions(options: DiscoveryOptions = {}): Promise<RevitSessionInfo[]> {
  const env = options.env ?? process.env;
  const dir = options.sessionsDir !== undefined ? options.sessionsDir : resolveSessionsDir(env);
  const probeTimeoutMs = options.probeTimeoutMs ?? PROBE_TIMEOUT_MS;
  const fallbackPort = options.fallbackPort ?? LEGACY_FALLBACK_PORT;

  const files = readSessionFiles(dir);
  const ports = [...new Set(files.map((file) => file.port))];
  const claimsFallback = ports.includes(fallbackPort);
  const probePorts = claimsFallback ? ports : [...ports, fallbackPort];

  const probes = new Map<number, ProbeOutcome>();
  await Promise.all(
    probePorts.map(async (port) => {
      probes.set(port, await probeSessionInfo("127.0.0.1", port, probeTimeoutMs));
    })
  );

  const sessions: RevitSessionInfo[] = [];
  const seen = new Set<string>();

  const add = (session: RevitSessionInfo) => {
    if (seen.has(session.id)) return;
    seen.add(session.id);
    sessions.push(session);
  };

  for (const file of files) {
    const probe = probes.get(file.port);
    if (probe?.kind === "info") {
      if (probe.session.sessionId === file.sessionId) {
        add({
          id: file.sessionId,
          sessionId: file.sessionId,
          pid: probe.session.pid ?? file.pid,
          port: probe.session.port ?? file.port,
          revitVersion: probe.session.revitVersion ?? file.revitVersion,
          activeDocument: probe.session.activeDocument ?? file.activeDocument,
          openDocuments: file.openDocuments,
          state: probe.session.state,
        });
      } else {
        // The port now runs a different session: the file is stale, the live plugin stays.
        add(fromProbe(probe));
      }
    } else {
      add({
        id: file.sessionId,
        sessionId: file.sessionId,
        pid: file.pid,
        port: file.port,
        revitVersion: file.revitVersion,
        activeDocument: file.activeDocument,
        openDocuments: file.openDocuments,
        state: "unknown",
      });
    }
  }

  if (!claimsFallback) {
    const probe = probes.get(fallbackPort);
    if (probe?.kind === "info") {
      add(fromProbe(probe));
    } else if (probe?.kind === "method-not-found") {
      add({
        id: `port-${fallbackPort}`,
        sessionId: null,
        pid: null,
        port: fallbackPort,
        revitVersion: null,
        activeDocument: null,
        openDocuments: [],
        state: "older-plugin",
      });
    }
  }

  return sessions.sort(
    (a, b) => a.port - b.port || (a.pid ?? 0) - (b.pid ?? 0) || a.id.localeCompare(b.id)
  );
}

function fromProbe(probe: { kind: "info"; session: Partial<SessionFile> & { sessionId: string; state: "ready" | "busy" } }): RevitSessionInfo {
  return {
    id: probe.session.sessionId,
    sessionId: probe.session.sessionId,
    pid: probe.session.pid ?? null,
    port: probe.session.port ?? 8080,
    revitVersion: probe.session.revitVersion ?? null,
    activeDocument: probe.session.activeDocument ?? null,
    openDocuments: probe.session.openDocuments ?? [],
    state: probe.session.state,
  };
}

function readSessionFiles(dir: string | null | undefined): SessionFile[] {
  if (!dir) return [];
  let names: string[];
  try {
    names = fs.readdirSync(dir).sort();
  } catch {
    return [];
  }
  const files: SessionFile[] = [];
  for (const name of names) {
    if (!name.endsWith(".json") || files.length >= MAX_SESSION_FILES) continue;
    let raw: unknown;
    try {
      raw = JSON.parse(fs.readFileSync(path.join(dir, name), "utf8"));
    } catch {
      continue;
    }
    const parsed = parseSessionFile(raw);
    if (parsed && isPidAlive(parsed.pid)) files.push(parsed);
  }
  return files;
}

function describeState(state: RevitSessionState): string {
  switch (state) {
    case "ready":
      return "ready";
    case "busy":
      return "busy";
    case "unknown":
      return "unknown (no answer; Revit may be busy)";
    case "older-plugin":
      return "older plugin (no session file, no identity check)";
  }
}

export function sessionLabel(session: RevitSessionInfo): string {
  if (session.state === "older-plugin") {
    return `older plugin, port ${session.port}`;
  }
  const revit = session.revitVersion ? `Revit ${session.revitVersion}` : "Revit";
  const pid = session.pid !== null ? `, pid ${session.pid}` : "";
  const docPart = session.activeDocument ? `, document "${session.activeDocument}"` : ", no document open";
  return `${revit}${docPart}, port ${session.port}${pid}`;
}

export function sessionDisplayToken(session: RevitSessionInfo): string {
  if (session.state === "older-plugin" || !session.sessionId) return `port-${session.port}`;
  return session.sessionId.slice(0, 8).toLowerCase();
}

export type TokenResolution =
  | { kind: "resolved"; session: RevitSessionInfo }
  | { kind: "unknown"; token: string }
  | { kind: "ambiguous"; token: string; matches: RevitSessionInfo[] };

export function resolveSessionToken(sessions: RevitSessionInfo[], token: string): TokenResolution {
  const wanted = token.trim().toLowerCase();
  if (!wanted) return { kind: "unknown", token };
  const exact = sessions.find((session) => session.sessionId?.toLowerCase() === wanted);
  if (exact) return { kind: "resolved", session: exact };
  if (wanted.length === 8) {
    const matches = sessions.filter((session) => session.sessionId?.toLowerCase().startsWith(wanted));
    if (matches.length === 1) return { kind: "resolved", session: matches[0] };
    if (matches.length > 1) return { kind: "ambiguous", token, matches };
  }
  const legacy = sessions.find((session) => sessionDisplayToken(session) === wanted);
  if (legacy) return { kind: "resolved", session: legacy };
  return { kind: "unknown", token };
}

export function formatSessionList(sessions: RevitSessionInfo[], pickedIds?: Set<string>): string {
  return sessions
    .map((session, index) => {
      const line = session.state === "older-plugin"
        ? `${index + 1}. ${sessionLabel(session)} - revitSession ${sessionDisplayToken(session)}`
        : `${index + 1}. ${sessionLabel(session)} - ${describeState(session.state)} - revitSession ${sessionDisplayToken(session)}`;
      return pickedIds?.has(session.id) ? `${line} (chosen earlier in this server process)` : line;
    })
    .join("\n");
}
