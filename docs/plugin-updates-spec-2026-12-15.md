# Revit MCP update check, version dialog, and auto-update mode

**Date:** 2026-12-15 · **Status:** IMPLEMENTED (uncommitted) · **Scope:** `plugin/` UI + update logic, minimal `server/` trigger hook · **Artboard:** [plugin-updates.html](artboards/plugin-updates.html) · **Predecessor:** [plugin-ui-spec-2026-12-02.md](plugin-ui-spec-2026-12-02.md)

Give the operator one place to see which version of every MCP component is installed, whether a newer one exists on the office feed — and then, by default, do the checking, downloading, and setup automatically, with no prompts, whenever nothing is blocking.

## Current-state inventory

| Surface / channel | Current content and behavior | Evidence |
| --- | --- | --- |
| Ribbon panel | Two buttons only: Start/Stop MCP Server, Settings. | `plugin/Core/Application.cs:23,32` |
| Settings window | Nav with sole "Command Sets" item; persistent service-status band above the page frame. | `plugin/UI/SettingsWindow.xaml:19-48` |
| Command source band | Shows managed/local command source on the Command Sets page; update outcomes are log-only. | `plugin/UI/CommandSetSettingsPage.xaml:24-27`; `plugin/Core/CommandSetUpdater.cs:198,213` |
| Plugin version | AssemblyVersion/AssemblyFileVersion on RevitMCPPlugin.dll; distributed as kit zips `mcp-servers-for-revit-<v>-Revit<year>.zip`. | `plugin/Properties/AssemblyInfo.cs:35-36`; `server/scripts/publish-update.ts:160-163` |
| Command set channel | Managed sets under `.managed/<year>/<version>/` with `current.json` pointer; latest from `{serverUrl}/commandset/<year>/manifest.json`; a loaded DLL applies only from the next Revit session. | `plugin/Core/CommandSetUpdater.cs:36-48,190,276-309` |
| Server exe | Installed at `%LOCALAPPDATA%\revit-mcp\revit-mcp.exe`; self-updater stages to `updates\` + `pending.json`, swap helper re-invokes the exe with `--apply-update` on process exit (60 s rename retry); CLI verbs `--version` / `upgrade`; kill switch `REVIT_MCP_UPDATER=off`; MCP tool `get_server_version` reports `{version, updateAvailable, stagedVersion, feedUrl, updaterEnabled}`. | `server/src/updater.ts`; commit 8f81c2c |
| Feed layout | Per version: `revit-mcp-win-x64-<v>.exe`, six add-in kit zips, `latest.yml` (multi-asset, version + sha512 per asset). Kit and exe share one version. Feed: `http://172.16.20.5/opencode-updates/mcp-revit/win/`. `install.ps1` on the feed does the full colleague install, fail-closed sha512 verify, needs Revit closed. | `server/scripts/publish-update.ts:9,160-163`; `server/scripts/install.ps1` |
| Gap | No UI shows any version or update state; nothing checks or downloads automatically — updates happen only when someone runs `install.ps1` or the dialog-less self-updater fires from a running server. | — |

## Target design

### A — Auto-update mode (the default flow)

When enabled (default ON; see gates below), the plugin runs unattended, once per Revit session, shortly after startup and off the main-thread path:

1. **Auto-check (concurrent, async HTTP, 10 s timeout each):**
   - Server exe + plugin kit: feed `latest.yml` (version + per-asset sha512).
   - Command Set: `{serverUrl}/commandset/<year>/manifest.json`.
2. **Auto-download (fail-closed, sha512-verified before anything is used):**
   - Command Set: existing `CommandSetUpdater` download path → `.managed/<year>/<version>/` + `current.json` switch. Applies from the next Revit session; the loaded session is untouched.
   - Server exe: trigger the existing self-updater (`revit-mcp.exe upgrade`, detached) → staged + `pending.json`; the swap helper applies it on the next server process exit/start. No new mechanism.
   - Plugin kit: download + extract the year-matched kit zip to a staging folder beside the loaded add-in. The loaded DLL is locked while Revit runs — this is the one component that cannot be set up in-session.
3. **Auto-setup of the plugin kit — when the blocking file is gone:** on Revit shutdown, if a staged kit is newer than the loaded DLL, spawn a detached helper (same pattern as the server's `--apply-update` helper) that waits for the DLL lock to release (bounded retry, e.g. 120 s) and copies the staged files over the add-in folder (the plugin knows its own install folder via `Assembly.Location`). The new version applies on the next Revit start. Fail-closed: any copy failure leaves the old add-in intact; never a partial folder.
4. **Notify, don't ask:** each completed auto-step raises one best-effort toast (ToastNotifier contract — never throws): "Command Set 1.5.0 installed — applies next Revit session", "Server 1.5.0 staged — applies on next start", "Plugin 1.5.0 downloaded — installs when Revit restarts". No dialogs, no confirmations.

**Gates — auto mode proceeds only when nothing is blocking:**
- Feed/manifest reachable and sha512 verifies (fail-closed, as `install.ps1`).
- Latest version strictly newer than installed (semver); equal/older → no-op.
- Not disabled: `update.json` `"autoUpdate": false` turns the whole mode off (dialog still works manually); server side honours its existing `REVIT_MCP_UPDATER=off` kill switch.
- One auto-run per Revit session (no repeated downloads); outcomes logged; errors are silent to the user except a single status-band hint.
- The command set is never hot-swapped mid-session; the plugin DLL is never replaced while loaded.

### B — The Updates dialog (visibility + manual control)

Modal, ~520 px wide. Title "Updates"; caption "Last checked HH:MM" (or "Not checked yet" / "Auto-check at startup"). Three component rows — installed version, latest version, status, action:

| Row | Installed from | Latest from | Manual action when newer |
| --- | --- | --- | --- |
| MCP Server | version reported by the self-updater / exe | feed `latest.yml` | "Update now" → trigger staged self-update; server restarts |
| Plugin (Revit add-in) | loaded RevitMCPPlugin.dll assembly version | feed `latest.yml` | "Update now" → download + stage; installs when Revit restarts |
| Command Set | `.managed/<year>/current.json` | command-set manifest | "Update now" → download via CommandSetUpdater; applies next session |

Status values (shape + text + colour, never colour alone): `Up to date ✓`, `Update available ▲`, `Downloading…`, `Staged — applies on restart ▲`, `Unreachable ✕` (Retry), `Not configured —` (hint about `update.json`). Footer: auto-update toggle ("Automatically download and install updates", on by default) + "Check again" (primary) + "Close". A feed-wide failure shows one banner, not three identical errors.

### C — Button placement

- **Winner:** "Check for updates" button at the right end of the persistent SettingsWindow status band, with a small ▲ badge when an auto-check found something (the badge is the only passive cue).
- **Rejected:** third ribbon button (maintenance, not daily flow); "Updates" nav page (hides behind navigation).

## Non-goals

- No mid-session hot-swap of the plugin DLL or command set (Revit cannot; the UI says so).
- No changes to the feed, publisher, or command-set protocol; `server/` change is limited to whatever trigger hook `upgrade` needs from the plugin (it already exists as a CLI verb — likely zero server change).
- No dark theme (plugin implements Light tokens only).

## Ownership after approval

- `lead-revit-runtime`: AutoUpdater (check/download/stage/shutdown helper), Updates dialog WPF, status-band button + badge, auto-update toggle, `update.json` `autoUpdate`/`feedUrl` keys, toasts.
- `lead-mcp-server`: only if a trigger hook is needed beyond the existing `upgrade` CLI verb / staged updater.
- `lead-quality-release`: tests (incl. a simulated lock-retry helper test), docs, build/solution wiring.

## Implementation notes

- Plugin kits stage at `%LOCALAPPDATA%\revit-mcp\plugin-updates\<version>\kit`; a detached PowerShell helper waits for the Revit DLL lock to clear, then swaps the staged kit with a backup rollback path.
- The server remains unchanged: installed version is read with `revit-mcp.exe --version` and server staging invokes detached `revit-mcp.exe upgrade`.

## Open questions for review

1. Auto-update default: ON for everyone (kill switch per machine via `update.json`), or OFF until an operator opts in? (Spec assumes ON — "let it auto".)
2. Plugin kit swap-on-exit: accept the detached-helper design (waits for Revit to close,
 then copies), or keep plugin updates manual ("Open kit")?
3. `feedUrl`: default to the office feed constant, or require it in `update.json`?
4. Check cadence: once per Revit session at startup (proposed), or also on a timer while Revit stays open?
