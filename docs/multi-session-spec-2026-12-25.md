# Revit MCP multi-session: automatic ports and session picker

**Date:** 2026-12-25 · **Status:** P1 and P2 implemented, released in 1.7.0; P3 (Connection dialog) and P4 (shared HTTP) open · **Scope:** `plugin/`, `server/`, shared HTTP later · **Artboard:** [multi-session.html](artboards/multi-session.html)

Support several Revit processes on one PC. One Revit keeps current behaviour. With two or more, the user chooses once per chat. The system never guesses and never silently changes Revit.

## Current-state inventory

| Surface | Current behavior | Evidence |
| --- | --- | --- |
| Plugin port | One port setting, default 8080. It is read at plugin initialization. The registry is beside the plugin, so all Revits of the same year share it. Different years have separate files. | `plugin/Configuration/ServiceSettings.cs:19-20`; `plugin/Core/SocketService.cs:95-99`; `plugin/Utils/PathManager.cs:49-59` |
| Second start | `TcpListener.Start()` fails on the configured port. The error reaches the toast. No alternate-port retry. | `plugin/Core/SocketService.cs:109-145`; `plugin/Core/MCPServiceConnection.cs:31-42` |
| Settings UI | Port is display-only. | `plugin/UI/SettingsWindow.xaml.cs:56-61` |
| Local server target | Per-call `AsyncLocalStorage` target, with a connection queue per host:port. Stdio reads `REVIT_HOST` / `REVIT_PORT` once, defaulting to localhost:8080. No discovery or selection. | `server/src/utils/revitTarget.ts:9-35`; `server/src/utils/ConnectionManager.ts:4-26` |
| HTTP server | IP mode uses one `revitPort` for all callers. Token mode has `revitPort` per user. Neither model selects a Revit session. | `server/src/http/httpServer.ts:81-87`; `server/src/http/users.ts:6-10,50,94` |
| Existing session command | `get_revit_session` reports PID, version, active and open documents, but goes through Revit’s main thread. It cannot answer during a busy command or modal dialog and sees only its connected Revit. | `commandset/Commands/Core/GetRevitSessionCommand.cs:8-10` |
| Current plugin concurrency risk | Each TCP client gets its own thread. Requests execute without a lock. A shared handler receives parameters, waits, then returns a shared result, so two clients can mix parameters/results. This was read in code, not reproduced. | `plugin/Core/SocketService.cs:183-187,294`; `commandset/Commands/JsonParameterCommandBase.cs:26-34` |
| Server timeout | Default command timeout is 120 s. | `server/src/utils/SocketClient.ts:100` |

### Measured Windows binding result

On this PC, `0.0.0.0` then `0.0.0.0` gives `AddressAlreadyInUse`. `0.0.0.0` then `127.0.0.1`, and the reverse order, both bind silently. Exclusive binding conflicts in both directions. Therefore another program on `127.0.0.1:8080` can receive traffic silently. Use `ExclusiveAddressUse=true`.

A closed localhost port took 2035 ms to refuse. Discovery must not scan ports one by one.

OpenCode observation: one `revit-mcp.exe` had parent `opencode-cli.exe`. Several chats likely share it, but this was not tested. A remembered server-wide selection could redirect another chat.

## Target design

### A. Plugin ports

1. Start on preferred port, default 8080.
2. If unavailable, try each next free port through 8089.
3. Set `ExclusiveAddressUse=true` before binding.
4. Toast and ribbon tooltip show the actual port.
5. If all ten are used, show a clear error with a button that opens the Connection dialog.

The Connection dialog is a proposed 520 px modal, opened from a new `Connection...` button beside `Check for updates` in the Settings status band. It has Automatic (recommended), Fixed port (1024–65535), live availability text, the shared-same-year preference, visible local sessions, Apply and Close. Apply is disabled for a used port or a running command.

### B. Local session file

Each running plugin writes `%LOCALAPPDATA%\revit-mcp\sessions\<pid>.json` atomically at Start, updates it on document/view change, and deletes it at Stop. Ignore and clean a file if the process no longer exists or its start time differs.

```json
{
  "schema": 1,
  "sessionId": "f2c8cba9-2b1d-4f44-9b79-1b6e10c3d9ee",
  "pid": 4120,
  "processStartUtc": "2026-12-25T09:20:00Z",
  "port": 8080,
  "revitVersion": "2025",
  "pluginVersion": "illustrative",
  "activeDocument": "Tower A",
  "openDocuments": ["Tower A", "Tower A coordination"],
  "updatedUtc": "2026-12-25T09:22:00Z"
}
```

All values in this example are illustrative.

### C. Socket discovery method

Add plugin-level JSON-RPC method `mcp_session_info`. It runs on the socket thread from cached session data, with no `ExternalEvent`. It can answer while Revit is busy. It returns the connected Revit and other valid local session files. A connected Revit reports `ready` or `busy`; other discovered sessions report `unknown`.

```json
{"jsonrpc":"2.0","id":"info-1","method":"mcp_session_info","params":{}}
```

```json
{"jsonrpc":"2.0","id":"info-1","result":{"session":{"sessionId":"f2c8cba9-2b1d-4f44-9b79-1b6e10c3d9ee","pid":4120,"processStartUtc":"2026-12-25T09:00:00Z","port":8080,"revitVersion":"2025","pluginVersion":"1.6.0","activeDocument":"Tower A","openDocuments":["Tower A","Tower B"],"state":"ready"},"sessions":[{"sessionId":"f2c8cba9-2b1d-4f44-9b79-1b6e10c3d9ee","pid":4120,"processStartUtc":"2026-12-25T09:00:00Z","port":8080,"revitVersion":"2025","pluginVersion":"1.6.0","activeDocument":"Tower A","openDocuments":["Tower A","Tower B"],"state":"ready"}]}}
```

Response values are illustrative. `MethodNotFound` means old plugin; display it as “older plugin, port 8080”.

### D. Session identity and wait contract

Every request may carry top-level JSON-RPC fields `sessionId` and `timeoutMs`. `timeoutMs` is the total caller wait; the plugin default is `120000` milliseconds. The plugin compares `sessionId` before command execution. A mismatch returns `-32001` (`Revit session mismatch`). This stops a newly started Revit behind a reused port from receiving a selected session’s command. Old plugins ignore the field.

```json
{"jsonrpc":"2.0","id":"call-7","method":"create_beam","sessionId":"f2c8cba9-2b1d-4f44-9b79-1b6e10c3d9ee","timeoutMs":120000,"params":{"illustrative":"payload"}}
```

```json
{"jsonrpc":"2.0","id":"call-7","error":{"code":-32001,"message":"Revit session mismatch","data":{"expectedSessionId":"f2c8cba9-2b1d-4f44-9b79-1b6e10c3d9ee","actualSessionId":"new-session-id"}}}
```

Values are illustrative.

### E. One command at a time

The plugin queues or locks commands per Revit. Implement this first. When the queue limit has been passed, it returns `-32002` with `Revit is busy; the call was not started`; nothing ran. It sends no interim `waiting` frames because old servers expect one response per request. `mcp_session_info` exposes `busy`. On timeout, the server closes the socket so a queued call is dropped before it starts. This protects multiple server processes and multiple AI clients, where the current server-side queue cannot.

### F. Server tools and selection

Add read-only `list_revit_sessions` and `select_revit_session`. The latter accepts a session id or opens the picker through elicitation. Add an optional short `revitSession` parameter centrally in `ToolCatalog.capturingServer` (`server/src/catalog/ToolCatalog.ts:111-133`), not separately in about 150 tools. `revitSession` is the first eight characters of `sessionId`; use `port-8080` for an old plugin.

With two or more sessions:

- Read and model-changing tools must carry `revitSession`.
- The first missing id in a server process opens the picker. After an earlier pick, a call without an id returns the numbered chat list and nothing runs; the server never applies a remembered selection.
- A supplied id for a Revit that has gone asks again and never moves to another Revit.
- Results name the Revit used.
- `REVIT_PORT` explicitly set still wins and turns the picker off for compatibility.

With one session, no identifier is needed.

The picker offers one choice per row: Revit year, active document, port, PID and Ready/Busy state. PID distinguishes two sessions with the same document title. The AI application draws the form; this server supplies its labels and enum values only.

### G. Fallback

No elicitation capability, decline, cancel or timeout returns the numbered session list to the AI. The AI asks in chat and the server runs nothing until a valid selection arrives. A closed selected Revit asks again; it never moves to a different one.

Installed MCP SDK 1.26.0 includes `server.elicitInput` (`server/node_modules/@modelcontextprotocol/sdk/dist/esm/server/index.d.ts:158`). Client support is not uniform:

| Client | Source and status | Tested by us |
| --- | --- | --- |
| Claude Code terminal | Yes since 2.1.76: [changelog](https://code.claude.com/docs/en/changelog); live stdio test by [Elicitly](https://www.elicitly.ai/docs/elicitation/support-matrix/). | No |
| Claude Desktop chat, config server | No advertised capability in the same support matrix, captured 2026-09-06. | No |
| Claude Desktop Code tab | Unreliable: [open issue](https://github.com/anthropics/claude-code/issues/105334) reports auto-decline; [Anthropic docs](https://claude.com/docs/connectors/building/elicitation) describe remote-server forms. | No |
| OpenCode | Fix for forms not appearing merged 2026-10-22 in [PR 58184](https://github.com/anomalyco/opencode/pull/58184). This build is not tested. | No |

### H. Compatibility

- Revit 2020–2026 remains supported.
- New server plus old plugin works on port 8080 for one Revit. The old plugin ignores `sessionId`.
- Old server plus new plugin works on port 8080 for one Revit.
- `REVIT_PORT` explicitly set continues to win and disables the picker.

### I. Shared HTTP server, later phase

The server cannot read session files on the caller PC. It probes 8080–8089 on that PC in parallel with a short timeout and `mcp_session_info`. An explicit `X-Revit-Port` header and `revitPort` in `users.json` still win.

Firewall guidance changes from port 8080 to 8080–8089. In none mode, a LAN caller that can reach the server can already target a PC (`docs/shared-server-docker.md:183-185`). More open ports increase that exposure. Recommend token mode.

## Options compared

| Option | Two same-year Revits | Setup per user | AI context cost | Extra process | Verdict |
| --- | --- | --- | --- | --- | --- |
| Fixed ports by hand | No. It works only between different Revit years. | Edit each year’s `commandRegistry.json`; add one MCP entry per `REVIT_PORT`. | One full tool set per server entry, so the tool list grows. | No | Possible today, but not suitable. |
| Automatic ports + session picker | Yes. | One normal local MCP setup. | One short `revitSession` parameter where needed. | No | **Winner.** |
| Central broker process | Yes. | Install, update and keep a broker alive. | Can stay small. | Yes | Reconsider only if shared HTTP is the main use. |

## Phases and acceptance criteria

1. **P1, `lead-revit-runtime`:** command lock, exclusive bind, automatic port selection, session file and `mcp_session_info`.
   - Accept: two and three live Revits, including two same-year Revits, receive unique ports. Session data contains process start time, plugin version and open documents. One Revit never runs two commands at once; its state is ready or busy.
2. **P2, `lead-mcp-server` and `lead-revit-runtime`:** discovery, `list_revit_sessions`, `select_revit_session`, picker, chat fallback and session check.
   - Accept: with two or more Revits, every read and model-changing call carries `revitSession`; one session needs none. The first missing id opens the picker, later missing ids return the chat list and run nothing. A mismatched or gone session stops before execution.
3. **P3, `lead-revit-runtime`:** Connection dialog and live port check.
   - Accept: automatic, fixed-free, fixed-used and command-running states behave as specified.
4. **P4, `lead-mcp-server`; `lead-quality-release`:** shared HTTP discovery, documentation and firewall guidance.
   - Accept: caller-PC parallel probing works; header and `users.json` port override discovery; token-mode guidance covers 8080–8089.

P1 and P2 ship together. P1 alone opens ports but does not provide safe selection. P2 relies on P1 discovery and identity protection.

## Live test results 2026-12-25

- Passed: two Revit 2025 instances and one Revit 2024 used ports 8080, 8081 and 8082.
- Passed: routing, including parallel calls and equal document titles; mismatch refusal; and normal close of a chosen Revit.
- Passed: with the Options dialog open, the call timed out at 60 s, later calls returned `-32002`, the disconnected call was dropped, and calls ran in the correct order after closing the dialog.
- Passed: model list updates on new, switch, save-as and close, including a Vietnamese title.
- Not tested live: Revit killed in Task Manager; picker form in a real AI app; Revit 2021-2023 and 2026; old plugin with new server; and new plugin with old server.

## Test matrix

| Test | Expected result |
| --- | --- |
| Two and three live Revits | Each instance is listed once with its actual port. |
| Two same-year Revits | They start on separate automatic ports. |
| Same document title twice | Picker distinguishes sessions by Revit year, port and PID. |
| Revit killed in Task Manager | Its session file is ignored and cleaned; selected session asks again. |
| Busy Revit or modal dialog | `mcp_session_info` still answers from cached data with `busy`; no interim `waiting` frame is sent. |
| One session, no id | The call runs without `revitSession`. |
| Session mismatch | Plugin returns `-32001` before command execution. |
| Two AI clients on one Revit | Plugin runs one command at a time; a queue-limit rejection is `-32002` and `mcp_session_info` reports busy. |
| Client disconnects or times out while queued | The server closes the socket and the queued call is dropped before it starts. |
| Missing id with two or more sessions | First request opens the picker; later requests return a numbered chat list and run nothing. |
| Read and model-changing calls with two or more sessions | Both require `revitSession`; the server never applies a remembered selection. |
| New server with old plugin; old server with new plugin | One Revit still works on 8080; old-plugin id is `port-8080`. |

## Non-goals

- Choosing a document inside one Revit. Tools act on that Revit’s active document.
- Scanning ports one by one with long connection waits.
- Remembering a global server-wide chat selection.
- Silently moving a closed or unavailable selected Revit call to another Revit.
- Shared HTTP server in the first local release.

## Decisions (2026-12-25)

1. **Ports 8080–8089:** approved.
2. **One chat normally works with one Revit and rarely changes it:** pick once per chat; the AI then passes `revitSession` on every call, with no repeated dialogs.
3. **Delivery order:** local PC first; shared HTTP server later in P4.

## Unresolved risks

| Risk | What remains | Required handling |
| --- | --- | --- |
| Wrong model edited | A user can choose the wrong line. | Show year, active document, port and PID; require `revitSession` for read and model-changing calls when two or more sessions run; report the Revit used. |
| Missing or stale selection | A call without an id or with an id for a closed Revit must not reach another Revit. | The server never applies a remembered selection. Show the picker or numbered chat list; a gone id asks again and never moves. |
| Old plugin | Old plugins ignore `sessionId`; the identity check gives no protection there. | Keep one-Revit compatibility on 8080. Mark old plugin clearly and do not claim identity protection. |
| Reused port | A Revit can close and another process can later use the port. | Use exclusive bind and check `sessionId` before each new-plugin command. |
| Two clients on one Revit | Current handler state can mix parameters and results. | Plugin command lock or queue must ship first. |
| Queued call timeout | A queued call can hit the 120 s default timeout and still run later after the AI was told it timed out. | Server closes the socket on timeout so the queued call is dropped before it starts. |
| Stale session file | A dead PID or reused PID can leave old data. | Validate PID and process start time, then clean invalid files. |
| Dialog not shown | Client form support is incomplete or unreliable. | Return numbered chat list. Nothing runs before a reply. |
| More LAN ports | Opening 8080–8089 increases exposure in none mode. | Document the risk and recommend token mode. |
