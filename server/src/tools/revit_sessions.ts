import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { ElicitRequestFormParams } from "@modelcontextprotocol/sdk/types.js";
import { errorResult } from "../catalog/ToolCatalog.js";
import { boundRevitTarget, defaultRevitTarget } from "../utils/revitTarget.js";
import {
  isHttpProcessMode,
  PICKER_TIMEOUT_MS,
  revitSessionRouter,
  sessionSelectionEnabled,
  type ElicitFn,
  type SessionRouter,
} from "../utils/sessionGate.js";
import { sessionDisplayToken, type RevitSessionInfo } from "../utils/revitSessions.js";

function elicitFrom(server: McpServer): ElicitFn {
  return (request: ElicitRequestFormParams) => server.server.elicitInput(request, { timeout: PICKER_TIMEOUT_MS });
}

function unavailableResult(): ReturnType<typeof errorResult> {
  return errorResult(
    "Revit session discovery is not available in this mode. Shared HTTP mode targets a fixed Revit per " +
      "caller (see docs/shared-server-docker.md); local stdio mode discovers sessions on this PC."
  );
}

function fixedTargetResult() {
  return {
    content: [
      {
        type: "text" as const,
        text: JSON.stringify(
          {
            mode: "fixed",
            target: defaultRevitTarget(),
            note:
              "REVIT_HOST or REVIT_PORT is set, so this server targets one fixed Revit address. " +
              "Session discovery and the session picker are disabled for compatibility.",
          },
          null,
          2
        ),
      },
    ],
  };
}

function jsonSessions(sessions: RevitSessionInfo[]) {
  return sessions.map((session) => ({
    revitSession: sessionDisplayToken(session),
    sessionId: session.sessionId,
    revitVersion: session.revitVersion,
    activeDocument: session.activeDocument,
    openDocuments: session.openDocuments,
    port: session.port,
    pid: session.pid,
    state: session.state,
  }));
}

const listHint =
  "Pass revitSession on every Revit tool call in this chat when more than one session is open. " +
  "The token is the first 8 characters of a session id (port-8080 for an old plugin); the full session id is also accepted. " +
  "The server never guesses and never switches Revit automatically.";

export function registerRevitSessionTools(server: McpServer, router: SessionRouter = revitSessionRouter) {
  server.tool(
    "list_revit_sessions",
    "List every Revit session running on this PC, with its revitSession id, Revit version, active document, " +
      "port, process id and ready/busy state. Read-only discovery from the local session files plus a live " +
      "probe, so it answers even while a Revit is busy. Use this before any tool call when several Revits may " +
      "be open, and pass the chosen revitSession on later calls.",
    {},
    async () => {
      if (boundRevitTarget() !== undefined || isHttpProcessMode()) return unavailableResult();
      if (!sessionSelectionEnabled()) return fixedTargetResult();
      const sessions = await router.listSessions();
      return {
        content: [
          {
            type: "text" as const,
            text: JSON.stringify(
              {
                sessions: jsonSessions(sessions),
                count: sessions.length,
                hint: listHint,
              },
              null,
              2
            ),
          },
        ],
      };
    }
  );

  server.tool(
    "select_revit_session",
    "Choose the Revit this chat should work with. With no sessionId it opens a picker form for the user; " +
      "if the client cannot show forms, or the user declines or cancels, it returns a numbered session list " +
      "to ask in chat instead. The choice is never applied silently: pass the returned revitSession on every " +
      "Revit tool call in this chat. A closed Revit is never replaced by another one automatically.",
    {
      sessionId: z
        .string()
        .min(1)
        .max(64)
        .optional()
        .describe(
          "revitSession id from list_revit_sessions. Omit to open the picker for the user."
        ),
    },
    async (args) => {
      if (boundRevitTarget() !== undefined || isHttpProcessMode()) return unavailableResult();
      if (!sessionSelectionEnabled()) {
        return errorResult(
          "REVIT_HOST or REVIT_PORT is set, so this server targets one fixed Revit address and has no session selection."
        );
      }
      const outcome = await router.selectSession(args.sessionId, elicitFrom(server));
      return outcome.isError
        ? errorResult(outcome.text)
        : { content: [{ type: "text" as const, text: outcome.text }] };
    }
  );
}
