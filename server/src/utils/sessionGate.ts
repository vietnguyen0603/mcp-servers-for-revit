import type { ElicitRequestFormParams, ElicitResult } from "@modelcontextprotocol/sdk/types.js";
import { defaultRevitTarget, type RevitTarget } from "./revitTarget.js";
import {
  discoverRevitSessions,
  formatSessionList,
  resolveSessionToken,
  sessionDisplayToken,
  sessionLabel,
  type RevitSessionInfo,
  type RevitSessionState,
  type TokenResolution,
} from "./revitSessions.js";

export const DISCOVERY_TTL_MS = 5_000;
export const PICKER_TIMEOUT_MS = 300_000;

export type ElicitFn = (request: ElicitRequestFormParams) => Promise<ElicitResult>;

export type SessionResolution =
  | { kind: "run"; target: RevitTarget; reportSession: RevitSessionInfo | null }
  | { kind: "blocked"; text: string };

export interface SelectOutcome {
  isError: boolean;
  text: string;
}

export interface SessionRouter {
  resolveCall(revitSession: string | undefined, elicit: ElicitFn): Promise<SessionResolution>;
  listSessions(): Promise<RevitSessionInfo[]>;
  selectSession(revitSession: string | undefined, elicit: ElicitFn): Promise<SelectOutcome>;
}

export function sessionSelectionEnabled(env: NodeJS.ProcessEnv = process.env): boolean {
  return !(env.REVIT_HOST?.trim() || env.REVIT_PORT?.trim());
}

export function isHttpProcessMode(env: NodeJS.ProcessEnv = process.env): boolean {
  return (env.MCP_TRANSPORT ?? "stdio").trim().toLowerCase() === "http";
}

export interface GateOptions {
  env?: NodeJS.ProcessEnv;
  sessionsDir?: string | null;
  probeTimeoutMs?: number;
  discoveryTtlMs?: number;
  discover?: () => Promise<RevitSessionInfo[]>;
}

function targetOf(session: RevitSessionInfo): RevitTarget {
  return {
    host: "127.0.0.1",
    port: session.port,
    ...(session.sessionId ? { sessionId: session.sessionId } : {}),
  };
}

function pickerStateLabel(state: RevitSessionState): string {
  if (state === "ready") return "Ready";
  if (state === "busy") return "Busy";
  return "Unknown";
}

function listBlock(sessions: RevitSessionInfo[], picked: Set<string>, header: string, footer: string): string {
  return `${header}\n${formatSessionList(sessions, picked)}\n${footer}`;
}

function askAgainFooter() {
  return (
    "Nothing ran. Repeat the call with revitSession set to the id this chat already uses. " +
    "If this chat has not chosen a Revit yet, ask the user which one to use (select_revit_session opens a picker), " +
    "then repeat the call with that revitSession. This server never guesses and never switches to another Revit on its own."
  );
}

function unmatchedTokenText(token: string, resolution: TokenResolution, verb: "run" | "selected"): string {
  if (resolution.kind === "ambiguous") {
    return (
      `revitSession "${token}" matches ${resolution.matches.length} Revit sessions; give the full ` +
      `session id from list_revit_sessions. Nothing was ${verb}.`
    );
  }
  return (
    `revitSession "${token}" does not match any live Revit session. The selected Revit may have closed; ` +
    `nothing was ${verb}. Use the 8-character token from list_revit_sessions, its full session id, or the ` +
    `old-plugin token port-<port>.`
  );
}

export class RevitSessionGate implements SessionRouter {
  private readonly picks = new Set<string>();
  private cache: { at: number; sessions: RevitSessionInfo[] } | null = null;
  private pickerPromise: Promise<RevitSessionInfo | null> | null = null;

  constructor(private readonly options: GateOptions = {}) {}

  private getCachedSessions(): RevitSessionInfo[] | null {
    const ttl = this.options.discoveryTtlMs ?? DISCOVERY_TTL_MS;
    return this.cache && Date.now() - this.cache.at < ttl ? this.cache.sessions : null;
  }

  private async discover(force: boolean): Promise<RevitSessionInfo[]> {
    const ttl = this.options.discoveryTtlMs ?? DISCOVERY_TTL_MS;
    if (!force && this.cache && Date.now() - this.cache.at < ttl) return this.cache.sessions;
    const sessions = this.options.discover
      ? await this.options.discover()
      : await discoverRevitSessions({
          env: this.options.env,
          sessionsDir: this.options.sessionsDir,
          probeTimeoutMs: this.options.probeTimeoutMs,
        });
    this.cache = { at: Date.now(), sessions };
    return sessions;
  }

  async resolveCall(revitSession: string | undefined, elicit: ElicitFn): Promise<SessionResolution> {
    if (!sessionSelectionEnabled(this.options.env)) {
      return { kind: "run", target: defaultRevitTarget(this.options.env), reportSession: null };
    }

    if (revitSession !== undefined && revitSession !== "") {
      const cached = this.getCachedSessions();
      if (cached !== null) {
        const hit = resolveSessionToken(cached, revitSession);
        if (hit.kind === "resolved") {
          this.picks.add(hit.session.id);
          return { kind: "run", target: targetOf(hit.session), reportSession: hit.session };
        }
      }
      const sessions = await this.discover(true);
      if (sessions.length === 0) {
        return {
          kind: "blocked",
          text:
            `The Revit this chat selected (revitSession "${revitSession}") is closed and no Revit is open. ` +
            "Nothing ran. Start Revit with the plugin loaded, or use list_revit_sessions once a Revit is running.",
        };
      }
      const token = resolveSessionToken(sessions, revitSession);
      if (token.kind !== "resolved") {
        return {
          kind: "blocked",
          text: listBlock(sessions, this.picks, unmatchedTokenText(revitSession, token, "run"), askAgainFooter()),
        };
      }
      this.picks.add(token.session.id);
      return { kind: "run", target: targetOf(token.session), reportSession: token.session };
    }

    const sessions = await this.discover(true);

    if (sessions.length === 0) {
      return { kind: "run", target: defaultRevitTarget(this.options.env), reportSession: null };
    }

    if (sessions.length === 1) {
      return { kind: "run", target: targetOf(sessions[0]), reportSession: null };
    }

    if (this.pickerPromise !== null) {
      return {
        kind: "blocked",
        text: listBlock(
          sessions,
          this.picks,
          "Several Revit sessions are open and a picker is already open in this server process. Nothing ran.",
          askAgainFooter()
        ),
      };
    }

    if (this.picks.size === 0) {
      const picked = await this.pickViaElicit(sessions, elicit);
      if (picked) {
        return { kind: "run", target: targetOf(picked), reportSession: picked };
      }
      return {
        kind: "blocked",
        text: listBlock(
          sessions,
          this.picks,
          "Several Revit sessions are open and none has been chosen yet, so nothing was run. No choice arrived (the picker form was declined, cancelled, unsupported or timed out).",
          askAgainFooter()
        ),
      };
    }

    const liveIds = new Set(sessions.map((s) => s.id));
    const livePickCount = [...this.picks].filter((id) => liveIds.has(id)).length;
    if (livePickCount === 0) {
      const picked = await this.pickViaElicit(sessions, elicit);
      if (picked) {
        return { kind: "run", target: targetOf(picked), reportSession: picked };
      }
      return {
        kind: "blocked",
        text: listBlock(
          sessions,
          this.picks,
          "Several Revit sessions are open but all previously chosen sessions are gone. No choice arrived (the picker form was declined, cancelled, unsupported or timed out).",
          askAgainFooter()
        ),
      };
    }

    return {
      kind: "blocked",
      text: listBlock(
        sessions,
        this.picks,
        "Several Revit sessions are open and this call carries no revitSession, so nothing was run. A Revit was already chosen earlier in this server process, so the picker is not opened again.",
        askAgainFooter()
      ),
    };
  }

  async listSessions(): Promise<RevitSessionInfo[]> {
    if (!sessionSelectionEnabled(this.options.env)) return [];
    return this.discover(true);
  }

  async selectSession(revitSession: string | undefined, elicit: ElicitFn): Promise<SelectOutcome> {
    const sessions = await this.discover(true);
    if (sessions.length === 0) {
      return {
        isError: true,
        text:
          "No live Revit session was found. Start Revit with the plugin loaded, or check REVIT_PORT/REVIT_HOST if a fixed Revit was intended.",
      };
    }

    if (revitSession !== undefined && revitSession !== "") {
      const token = resolveSessionToken(sessions, revitSession);
      if (token.kind !== "resolved") {
        return {
          isError: true,
          text: listBlock(
            sessions,
            this.picks,
            unmatchedTokenText(revitSession, token, "selected"),
            askAgainFooter()
          ),
        };
      }
      this.picks.add(token.session.id);
      return { isError: false, text: selectedMessage(token.session) };
    }

    if (sessions.length === 1) {
      return {
        isError: false,
        text:
          `Only one Revit session is live: ${sessionLabel(sessions[0])}. ` +
          `Tool calls run on it automatically, so no selection is needed; pass revitSession "${sessionDisplayToken(sessions[0])}" only to pin it explicitly.`,
      };
    }

    const picked = await this.pickViaElicit(sessions, elicit);
    if (picked) return { isError: false, text: selectedMessage(picked) };
    return {
      isError: true,
      text: listBlock(
        sessions,
        this.picks,
        "Several Revit sessions are open and no choice arrived (the picker form was declined, cancelled, unsupported or timed out). Nothing was selected.",
        askAgainFooter()
      ),
    };
  }

  private pickViaElicit(sessions: RevitSessionInfo[], elicit: ElicitFn): Promise<RevitSessionInfo | null> {
    this.pickerPromise = this._doPickViaElicit(sessions, elicit).finally(() => {
      this.pickerPromise = null;
    });
    return this.pickerPromise;
  }

  private async _doPickViaElicit(sessions: RevitSessionInfo[], elicit: ElicitFn): Promise<RevitSessionInfo | null> {
    try {
      const tokens = sessions.map((session) => sessionDisplayToken(session));
      const enumValues =
        new Set(tokens).size === tokens.length ? tokens : sessions.map((session) => session.id);
      const result = await elicit({
        mode: "form",
        message:
          "Several Revit sessions are running on this PC. Choose the Revit this chat should work with. This choice is not switched automatically later.",
        requestedSchema: {
          type: "object",
          properties: {
            revitSession: {
              type: "string",
              title: "Revit session",
              enum: enumValues,
              enumNames: sessions.map((session) => `${sessionLabel(session)} — ${pickerStateLabel(session.state)}`),
            },
          },
          required: ["revitSession"],
        },
      });
      if (result.action !== "accept") return null;
      const chosen = (result.content ?? {}) as Record<string, unknown>;
      if (typeof chosen.revitSession !== "string") return null;
      const resolved = resolveSessionToken(sessions, chosen.revitSession);
      if (resolved.kind !== "resolved") return null;
      this.picks.add(resolved.session.id);
      return resolved.session;
    } catch {
      return null;
    }
  }
}

function selectedMessage(session: RevitSessionInfo): string {
  return (
    `Selected ${sessionLabel(session)} (${describeState(session.state)}). ` +
    `Pass revitSession "${sessionDisplayToken(session)}" on every Revit tool call in this chat. ` +
    `The server never applies this choice silently to calls without revitSession.`
  );
}

function describeState(state: RevitSessionInfo["state"]): string {
  return state === "unknown" ? "state unknown, Revit may be busy" : state;
}

/** Process-wide router used by the tool catalog in stdio mode. */
export const revitSessionRouter: SessionRouter = new RevitSessionGate();
