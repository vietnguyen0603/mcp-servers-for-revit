# Auto-dismissing Revit dialogs during MCP commands — research

Problem: a Revit dialog (warning, error, "unresolved references", third-party popup …) appears while
an MCP command is running. Revit's UI thread sits in the dialog's modal loop, the ExternalEvent handler
never returns (or never starts), `RaiseAndWaitForCompletion` times out, and every following MCP call
times out too until a human clicks the dialog.

## Implementation status

- Steps 1-2 done on `feat/dialog-auto-dismiss`: `plugin/Core/McpCommandScope.cs`,
  `plugin/Core/FailureGuard.cs` (registered in `Application.OnStartup`), scope opened in
  `SocketService.ProcessJsonRPCRequest`. Object results get a `revitFailures` block
  (`handling`, `items[{transaction, severity, message, elementIds, action}]`); errors get a
  `[Revit failures: …]` suffix. Mode from `settings.failureHandling` in the command registry JSON
  (`rollback` default / `resolve` / `off`). Live Revit test pending.
- Known gap: when a command times out, its handler may still run later with no scope open, so its
  failures show Revit's normal dialog.

## State before this work (2026-10-16)

| Area | What exists |
|---|---|
| Transaction failures | ~10 handlers set their own `IFailuresPreprocessor` (`DocumentationUtils.WarningSwallower`, `ModelSelectionUtils.QuietFailures`, `JoinFailurePreprocessor`, `DeleteWarningSuperUtils`, …). The other handlers commit plain `Transaction`s (incl. `TransactionUtils.ExecuteInTransaction`), so any warning/error they raise can show a modal dialog. |
| Revit task dialogs / message boxes | Nothing subscribes to `DialogBoxShowing`. |
| Native / add-in / Windows dialogs | Nothing. |
| Busy detection | None — a blocked Revit is reported only as `Command timed out after 120 s` (`server/src/utils/SocketClient.ts:144`). |
| Plugin hooks | `plugin/Core/Application.OnStartup` (only ribbon), `SocketService.ProcessJsonRPCRequest` (socket thread, calls `command.Execute`). |

Useful fact: `command.Execute` runs on the **socket thread**; only the handler runs on Revit's UI thread.
So the plugin can mark "an MCP command is in flight" around `command.Execute`, and code on a
background thread can still run while the UI thread is blocked by a dialog.

## Dialog types and how to catch each one

### 1. Transaction failures (warnings / errors) — most common

Examples: "Highlighted walls overlap", "Elements have duplicate Type Mark", "Beam or brace is
slightly off axis", "Can't keep elements joined", "Instance(s) of X not cutting anything", error
"Can't create …" with the *Delete Element(s)* / *Cancel* buttons.

API: **`Application.FailuresProcessing`** (`Autodesk.Revit.ApplicationServices.Application`, all
versions 2020-2027). It fires for *every* transaction whose failures were not already handled by
a per-transaction preprocessor, so one subscription covers all ~150 handlers without touching them.

```csharp
app.FailuresProcessing += (s, e) =>
{
    if (!McpCommandScope.IsActive) return;          // never touch the user's own work
    var fa = e.GetFailuresAccessor();
    var log = McpCommandScope.Current;               // collected into the MCP response
    bool rollback = false;
    foreach (var f in fa.GetFailureMessages())
    {
        log.Add(f.GetSeverity(), f.GetDescriptionText(), f.GetFailingElementIds());
        switch (f.GetSeverity())
        {
            case FailureSeverity.Warning:
                fa.DeleteWarning(f); break;
            case FailureSeverity.Error when f.HasResolutions():
                fa.ResolveFailure(f); break;         // default resolution, e.g. "Delete Element(s)", "Unjoin"
            default:
                rollback = true; break;              // error w/o resolution, DocumentCorruption
        }
    }
    e.SetProcessingResult(rollback ? FailureProcessingResult.ProceedWithRollBack
                                   : FailureProcessingResult.ProceedWithCommit);
};
```

Notes
- Existing preprocessors run first and keep working; the event only sees what they leave.
- `ResolveFailure` with the default resolution may delete elements (that is what "Delete Element(s)"
  does). Make it a policy: `resolveErrors: "resolve" | "rollback"` (default `rollback` is safer; the
  AI gets the error text and can retry). Report deleted ids either way.
- After `ProceedWithRollBack`, `Transaction.Commit()` returns `TransactionStatus.RolledBack` — handlers
  that ignore the status will claim success. The collected failure log in the response fixes that
  for the AI even if the handler doesn't check.
- Warnings are worth returning, not just swallowing: "duplicate mark", "off axis", "room not enclosed"
  are exactly what the AI should know.

### 2. Revit task dialogs and message boxes

Examples: "Unresolved References" on open, "Missing Third Party Updaters", "Model upgrade", "Local
changes not synchronized", "Delete … view(s)?", "The family already exists", audit prompts, many
"are you sure" confirmations raised by API calls.

API: **`UIControlledApplication.DialogBoxShowing`** (subscribe in `OnStartup`), args are one of:
- `TaskDialogShowingEventArgs` — `DialogId`, `Message`
- `MessageBoxShowingEventArgs` — `Message`, `DialogType` (Win32 MB_* flags)
- `DialogBoxShowingEventArgs` — `DialogId` for other native Revit dialogs

Answer with `e.OverrideResult(int)`: `TaskDialogResult` values (Ok 1, Cancel 2, Retry 4, Yes 6, No 7,
Close 8, CommandLink1-4 = 1001-1004) or Win32 IDOK/IDCANCEL/IDYES/IDNO for message boxes.
`OverrideResult` returns `false` when the dialog can't be overridden.

Policy = table keyed by `DialogId`, plus a default:

| DialogId (verify from log) | Answer |
|---|---|
| `TaskDialog_Unresolved_References` | 1002 "Ignore and continue opening" |
| `TaskDialog_Missing_Third_Party_Updaters` | 1001 "Continue working with the file" |
| `TaskDialog_Local_Changes_Not_Synchronized_With_Central` | Close (8) |
| `TaskDialog_Save_File` / save-changes prompts on close | No — never save implicitly |
| unknown, task dialog | Cancel (2) — non-destructive, logged and reported |
| unknown, message box with only OK | OK (1) |

The IDs above are the commonly documented ones but must be **confirmed by logging**: step 1 of the
implementation logs every `DialogId` + `Message` + chosen answer to the plugin log and to the MCP
response, run the usual test jobs (open/link/copy/delete views/purge/families), then fill the table.

Limits: the event does **not** fire for dialogs of other add-ins (WPF/WinForms), Windows common
dialogs, some native dialogs (licensing, crash, some worksharing dialogs), and transaction failure
dialogs (those go through #1).

### 3. Everything else — Win32 / UI Automation watchdog (fallback)

A background thread that runs only while an MCP command is in flight and has been waiting more than
~3 s:

1. Revit main window = `Process.GetCurrentProcess().MainWindowHandle`; Revit UI thread from
   `GetWindowThreadProcessId`.
2. Modal dialog present ⇔ `IsWindowEnabled(main) == false` and `EnumThreadWindows(uiThread)` finds a
   visible, enabled top-level window other than the main window.
3. Read it: title (`GetWindowText`), static texts and buttons (`EnumChildWindows`, class `Button`),
   or **UI Automation** (`System.Windows.Automation`, available on net48 and net8-windows) for WPF
   windows and comctl32 TaskDialogs whose buttons are not child HWNDs.
4. Click from an allow-list (`OK`, `Close`, `Continue`, `Ignore`, `Cancel`…), per-title rules first:
   `InvokePattern.Invoke()` (UIA) or `PostMessage(btn, BM_CLICK)`. Use **PostMessage**, never
   SendMessage — the target thread is busy in its modal loop. Last resort: `PostMessage(dlg, WM_CLOSE)`.
5. Record title/text/button clicked in the command's dialog log.

Works on all dialogs regardless of origin, but it is blind (clicks by caption, captions are localized:
EN/VI/… Revit). Keep it opt-in (`watchdogMode: "off" | "report" | "dismiss"`, default `report`).

## Make the MCP side fail fast instead of hanging

Even with auto-dismiss, some dialogs (the user's own, an add-in's) will block. The MCP should not burn
2 minutes per call:

1. **Pre-flight check** in `SocketService.ProcessJsonRPCRequest` before `command.Execute`: if the main
   window is disabled (modal dialog open) return immediately
   `Revit is busy: dialog "<title>" is open — "<text>". Buttons: [OK, Cancel]`.
2. **Timeout enrichment**: when `RaiseAndWaitForCompletion` times out, the watchdog's snapshot of the
   blocking dialog goes into the error message.
3. **Two new tools that do not use ExternalEvent** (they run on the socket thread, so they work while
   Revit is blocked):
   - `get_revit_ui_state` → `{ busy, dialogs: [{ title, text, buttons }] }`
   - `click_dialog_button { title?, button }` → AI-in-the-loop dismissal for anything the policy
     doesn't cover.

## Prevent dialogs at the source (cheap wins)

| Situation | Fix |
|---|---|
| Open workshared/upgrade/links | `OpenOptions`: `DetachFromCentralOption` (done), `SetOpenWorksetsConfiguration`, `Audit=false`, `IgnoreExtensibleStorageSchemaConflict = true` |
| Copy between docs | `CopyPasteOptions.SetDuplicateTypeNamesHandler(UseDestinationTypes)` — check all 12 `CopyElements` call sites |
| Load family that exists | `IFamilyLoadOptions` (overwrite params) instead of plain `LoadFamily` |
| Save / close | `SaveAsOptions.OverwriteExistingFile`, `Document.Close(false)` |
| `TransactionUtils.ExecuteInTransaction` | attach a default failure handler there too (belt and braces) |

## Recommended implementation (in order)

1. `McpCommandScope` (plugin): `AsyncLocal`-free static counter + per-command log, entered/exited around
   `command.Execute` in `SocketService` / `CommandExecutor`. Both events check it so the user's manual
   work is never affected.
2. Global `FailuresProcessing` handler (#1) + return `revitWarnings` / `revitErrors` /
   `dialogsDismissed` on every response (inject into the JSON-RPC result envelope in
   `CreateSuccessResponse`/`CreateErrorResponse`).
3. `DialogBoxShowing` handler (#2) in log-only mode → collect IDs on real jobs → fill the policy table →
   switch on.
4. Pre-flight busy check + `get_revit_ui_state` / `click_dialog_button` tools (#4).
5. Win32/UIA watchdog (#3), default `report`, `dismiss` opt-in via plugin settings.
6. Source-level prevention items as they are found.

Steps 1-2 alone remove most of the hangs (warnings and errors from plain transactions); all of it
lives in `plugin/`, so the command set and its ~150 handlers stay untouched.

Settings to expose in the plugin Settings page: `failureErrors: rollback|resolve`,
`dialogPolicy: off|log|dismiss`, `watchdog: off|report|dismiss`, per-DialogId overrides (JSON).
