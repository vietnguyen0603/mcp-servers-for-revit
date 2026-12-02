# Revit MCP plugin UI audit and target design

**Date:** 2026-12-02 · **Status:** P0, P1, and P2 implementation complete; live-host validation pending · **Scope:** `plugin/` ribbon, settings, command selection, and service feedback · **Tokens:** [plugin-ui-tokens.md](design/plugin-ui-tokens.md) · **Artboard:** [plugin-ui.html](artboards/plugin-ui.html)

P0-1/P0-2 add reliable service feedback and persistent status. P1-1 adds managed-command provenance and read-only selection; P1-2 adds the Light token implementation, layout minimums, focus treatment, and automation names; P1-3 adds page-level feedback. P2-1 updates the ribbon action/state wording after service actions, and P2-2 makes a persisted configured port authoritative while showing effective global settings read-only. Dark-theme selection, DPI/accessibility inspection, and live Revit behavior remain validation work.

## Current-state inventory

| Surface | Current content and behavior | Evidence |
| --- | --- | --- |
| Ribbon panel | `Revit MCP Plugin` panel. | `plugin/Core/Application.cs:14` |
| Service switch | `Revit MCP Switch`, Open/Close tooltip, 16px Image and 32px LargeImage. | `plugin/Core/Application.cs:16-23` |
| Settings ribbon item | Settings label, MCP Settings tooltip, 16px Image and 32px LargeImage. | `plugin/Core/Application.cs:25-31` |
| Embedded images | Service/settings PNG pairs are 16x16 and 32x32 resources. | `plugin/RevitMCPPlugin.csproj:64-71`; `plugin/Core/Ressources/*.png` |
| Availability | Both actions are enabled with no document open. | `plugin/Core/Application.cs:20,28`; `plugin/Core/AlwaysAvailable.cs:10-12` |
| Toggle dialog | TaskDialog says `Close Server` or `Open Server`. | `plugin/Core/MCPServiceConnection.cs:18-28` |
| Settings window | 850x500; 200px navigation with sole `CommandSet` item and frame. | `plugin/UI/SettingsWindow.xaml:8-29` |
| Window host | Revit-owned, centered, modeless WPF window. | `plugin/Core/Settings.cs:13-20` |
| Command Set page | Header, 250px command-set list, feature list, and five actions. | `plugin/UI/CommandSetSettingsPage.xaml:15-98` |
| Command grid | Enabled checkbox, name, description; fixed columns total 480px. | `plugin/UI/CommandSetSettingsPage.xaml:63-80` |
| Empty selection | Inline selection prompt after construction/deselection. | `plugin/UI/CommandSetSettingsPage.xaml:81-86`; `plugin/UI/CommandSetSettingsPage.xaml.cs:33-35,203-221` |
| Page dialogs | Load/save/folder outcomes use MessageBox. | `plugin/UI/CommandSetSettingsPage.xaml.cs:190-200,354-376` |
| Exposed settings | Only command enablement is editable; port, log level, and failure handling are hidden. | `plugin/UI/CommandSetSettingsPage.xaml:63-98`; `plugin/Configuration/ServiceSettings.cs:13-27` |
| Managed command mode | `update.json` can replace local selection; its progress/failure is log-only. | `plugin/Core/CommandManager.cs:53-65`; `plugin/Core/CommandSetUpdater.cs:94-150` |
| Service feedback | Port is hard-wired 8080; listener exceptions are swallowed; client/request states are not rendered. | `plugin/Core/SocketService.cs:79-84,94-114,138-215,218-280` |
| Logs and failures | Logs go to debug/file; Revit failures go to MCP result/log. | `plugin/Utils/Logger.cs:23-37`; `plugin/Core/FailureGuard.cs:23-26,129-135` |

## 1. Audit findings

| ID | Finding | Priority | Evidence |
| --- | --- | --- | --- |
| P0-1 | Start can claim success after a failed port bind. | P0 | `plugin/Core/MCPServiceConnection.cs:25-27`; `plugin/Core/SocketService.cs:98-113` |
| P0-2 | Service, client, command, and error state have no persistent UI. | P0 | `plugin/UI/SettingsWindow.xaml:16-29`; `plugin/Core/SocketService.cs:138-215`; `plugin/Utils/Logger.cs:23-37` |
| P1-1 | Local command selection can misrepresent managed-update mode. | P1 | `plugin/Core/CommandManager.cs:53-65`; `plugin/Core/CommandSetUpdater.cs:125-150` |
| P1-2 | Fixed, literal-color UI has no theme, DPI, focus, or automation contract. | P1 | `plugin/UI/SettingsWindow.xaml:8-29`; `plugin/UI/CommandSetSettingsPage.xaml:19,28,35,45,53,62,96` |
| P1-3 | Routine feedback is modal and does not persist on the page. | P1 | `plugin/UI/CommandSetSettingsPage.xaml.cs:190-200,354-376` |
| P2-1 | Ribbon wording names an action but not state or endpoint. | P2 | `plugin/Core/Application.cs:16-18` |
| P2-2 | Configurable global settings are hidden and port is overridden. | P2 | `plugin/Configuration/ServiceSettings.cs:13-27`; `plugin/Core/SocketService.cs:79-84` |

### P0-1. Start confirmation does not establish listener success

**Evidence.** `Start()` catches every exception and resets `_isRunning` (`plugin/Core/SocketService.cs:98-113`), but the caller immediately opens an `Open Server` TaskDialog (`plugin/Core/MCPServiceConnection.cs:25-27`).

**Current problem.** Port-in-use and other binding failures can be reported as a successful open.

**Target behavior.** Show `Starting`, then `Running on 8080` only after binding succeeds. Show `Unavailable` with cause, port, Retry, and Open log when it fails.

**Acceptance criteria.**

- Failed bind never presents green/running language.
- Unavailable names port 8080 and exposes Retry plus Open log.
- Stop shows `Stopped` only after listener stop completes.

### P0-2. Operational state is absent

**Evidence.** The settings shell contains only navigation and a frame (`plugin/UI/SettingsWindow.xaml:16-29`); connection/request work happens in socket threads (`plugin/Core/SocketService.cs:138-215`) and logs are file/debug only (`plugin/Utils/Logger.cs:23-37`).

**Current problem.** An operator cannot distinguish stopped, waiting, connected, executing, or degraded without a log or MCP client.

**Target behavior.** Add Overview as the first destination with text label, shape, port, client count, active command, last transition, last error, and log action. Color reinforces, never carries, state.

**Acceptance criteria.**

- Every state in the state model has a label and shape at 100%, 150%, and 200% DPI.
- Active command name appears only while it executes and clears at terminal result.
- Status actions precede navigation in tab order; icon-only actions have `AutomationProperties.Name`.

### P1-1. Command configuration lacks provenance

**Evidence.** Managed downloads replace Settings selection (`plugin/Core/CommandManager.cs:53-65`); updater falls back only when no current managed set exists (`plugin/Core/CommandSetUpdater.cs:125-150`).

**Current problem.** Users may save local selections that do not define the loaded command set.

**Target behavior.** Add a source strip: `Managed by <server> · version <version> · applies next Revit session` or `Local selection`. Managed mode is read-only.

**Acceptance criteria.**

- Managed mode does not enable Save command-selection.
- Local mode names source and Save scope.
- Fallback says `Using installed version` or `Using local selection` visibly.

### P1-2. Theme, DPI, and accessibility lack a contract

**Evidence.** Fixed 850x500, 200px, and 250px columns occur in the window/page (`plugin/UI/SettingsWindow.xaml:8-13`; `plugin/UI/CommandSetSettingsPage.xaml:23-26`) with literal colors across the page.

**Current problem.** Scaling can clip content; there is no dark path, visible focus standard, or accessible naming contract.

**Target behavior.** Use the companion WPF semantic tokens. Keep a 240px minimum navigation column, star-size the command grid, preserve command names before descriptions, and provide 2px focus and automation names. Use Dark only on verified 2024+ host support; 2020-2023 use Light.

**Acceptance criteria.**

- Normal text achieves at least 4.5:1 contrast on its own surface in each scheme.
- Tab order: Overview actions, navigation, command-set list, commands, bulk actions, Save.
- At 100%, 150%, and 200% DPI, Save remains visible and names do not clip before descriptions.

### P1-3. Modal feedback interrupts the workflow

**Evidence.** Load/save/folder outcomes are blocking `MessageBox` calls (`plugin/UI/CommandSetSettingsPage.xaml.cs:190-200,354-376`) and save composes a long command list (`plugin/UI/CommandSetSettingsPage.xaml.cs:342-358`).

**Current problem.** Routine confirmation blocks work and leaves no persistent outcome.

**Target behavior.** Use an accessible page status region for recoverable save/load outcomes. Reserve a modal confirmation for destructive work.

**Acceptance criteria.**

- Save reports `Saved <time> · <count> commands enabled` without modal interruption.
- Failure names the operation and exposes Copy details/Open log.
- Focus remains on Save after success and status is announced politely.

## 2. Target information architecture

| Order | Destination | Contents | Primary action |
| --- | --- | --- | --- |
| 1 | Overview | Service state, endpoint, active request, command source, last issue, log | Start / Stop / Retry |
| 2 | Command Sets | Provenance, command-set list, command table, unsaved changes | Save changes |
| 3 | Advanced | Port, failure handling, log level, config location, restart notice | Save advanced settings |
| 4 | About | Plugin/revit versions and diagnostics | Copy diagnostics |

Advanced is conditional: persistence exists but the port is currently overridden (`plugin/Configuration/ServiceSettings.cs:13-27`; `plugin/Core/SocketService.cs:79-84`).

## 3. Connection state model

| State | Trigger | Visible text | Actions |
| --- | --- | --- | --- |
| Stopped | initial/confirmed stop | `Stopped · not listening` | Start |
| Starting | start requested | `Starting on 8080` | progress; no duplicate Start |
| Running | listener bound, no client | `Running · 127.0.0.1:8080` | Stop, Copy endpoint, Open log |
| Client connected | TCP client connects | `Client connected · 1 client` | Stop, Copy endpoint |
| Executing | command running | `Running <command name>` | defined safe-stop policy |
| Unavailable | bind/start failed | `Unavailable · port 8080 is in use` | Retry, Open log, Copy details |
| Degraded | update/load fallback or command error | `Attention required · using installed version` | View details, Open log |

State updates marshal to the WPF dispatcher. Revit API work remains on the existing external-event/main-thread path.

## 4. Validation checklist

1. Parse the two existing XAML files as XML before implementation.
2. Verify `UIThemeManager` public API, namespace, and supported versions in Autodesk Revit API documentation; use Light fallback when unavailable.
3. Test Light/Dark at 100%, 150%, and 200% DPI in Revit 2020, 2024, and 2026.
4. Keyboard test Tab, Shift+Tab, Space, Enter, and Escape; all focusable controls show the 2px focus treatment.
5. Inspect tab order and `AutomationProperties.Name` with Accessibility Insights or equivalent.
6. Exercise stopped, successful start, port-in-use, client connected, executing, command error, update success, and update fallback.
7. Preserve paired 16px `Image` and 32px `LargeImage` ribbon assets.
8. Recompute contrast before implementation for primary/secondary/action/status text; every claimed text pair passes 4.5:1.

## Non-goals

- Changing socket lifecycle, external-event threading, configuration schema, commands, or any `plugin/` source.
- Claiming a Revit theme API before it is documentation-verified.
- Replacing Revit ribbon chrome or adding telemetry.

## Open questions

1. Which `UIThemeManager` member is supported in Revit 2024-2026 and safe from this add-in path? Recommendation: verify Autodesk docs and isolate behind version checks.
2. Is binding `IPAddress.Any` intended, or should deployment be loopback-only? (`plugin/Core/SocketService.cs:101`) Recommendation: decide endpoint security before exposing Copy endpoint.
3. Can Stop be offered during a Revit external-event command? Recommendation: disable it unless cancellation semantics are designed.
4. Should managed update receive a visible manual refresh? Current update applies next session (`plugin/Core/CommandSetUpdater.cs:25-34`). Recommendation: expose source/version/restart timing first.

## Unresolved risks

- Reliable UI status needs a start-result/error contract; the current service swallows start exceptions (`plugin/Core/SocketService.cs:98-113`).
- Managed mode can supersede saved local selection (`plugin/Core/CommandManager.cs:53-65`).
- Modeless WPF must preserve Revit main-thread/external-event safety (`plugin/Core/Settings.cs:13-20`).

## Appendix: P2 finding contracts

### P2-1. Ribbon wording omits current service state

**Evidence.** The toggle is always labelled `Revit MCP Switch` and its tooltip says `Open / Close mcp server` (`plugin/Core/Application.cs:16-18`).

**Current problem.** The label does not tell a user whether clicking starts or stops the listener, or which endpoint is affected.

**Target behavior.** Keep the icon asset pair, name the action in the button/tooltip, and expose current state in the Overview plus tooltip.

**Acceptance criteria.** The stopped tooltip says Start and port; the running tooltip says Stop and endpoint; 16px `Image` and 32px `LargeImage` remain assigned for both ribbon buttons.

### P2-2. Service settings exist but are neither editable nor authoritative

**Evidence.** `ServiceSettings` declares log level, port, and failure handling (`plugin/Configuration/ServiceSettings.cs:13-27`), but SocketService unconditionally assigns port 8080 (`plugin/Core/SocketService.cs:79-84`).

**Current problem.** Future settings UI could imply a configurable port that runtime ignores.

**Target behavior.** Do not expose Advanced editable values until persistence and runtime authority are designed; meanwhile show read-only effective values in diagnostics.

**Acceptance criteria.** No editable port field ships before a saved value controls listener binding; diagnostics state `Effective port: 8080` and failure-handling mode with its source.
