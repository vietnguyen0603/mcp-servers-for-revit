# mcp-revit Deployment and Release Runbook

This is the release-owner procedure for shipping the MCP server executable and
the Revit add-in to colleagues. A release has two independently deployed parts:

- The self-contained `server/dist/revit-mcp.exe`, installed per user and
  updated from the LAN feed.
- A Revit-year-specific AddIn layout, containing the plugin and command set,
  distributed as a zip and installed manually.

The LAN feed does not update the Revit plugin or command set.

## Before Release

### Version bump

Change only these version-bearing files:

```text
server/package.json
server/package-lock.json
plugin/Properties/AssemblyInfo.cs
```

Use the same `X.Y.Z` version in `server/package.json` and the two assembly
attributes in `AssemblyInfo.cs` as `X.Y.Z.0`. Refresh the lockfile with
`npm install --package-lock-only` from `server/`, then inspect the diff.

Do not run `scripts/release.ps1`. It performs `git reset --hard`, checks out and
pulls `main`, commits, tags, and prints a push command. The release owner
commits and tags personally after reviewing the complete diff.

### Server checks

From the repository root:

```powershell
cd server
npm test
npm run build
```

`npm test` runs the Vitest suite, including `server/tests/` and
`server/scripts/`. Record the reported test-file and test-count summary in the
release notes; do not treat a build-only pass as a test pass.

The live Revit tests under `tests/commandset/` require the .NET 10 SDK and a
licensed, running Revit 2025 or 2026 host. They are a separate verification
layer and cannot be replaced by the server tests.

## Build and Publish the Server

The executable build requires Bun and reads its version from
`server/package.json`. From `server/`, run:

```powershell
bun scripts/build-exe.ts
# equivalent package script:
npm run build:exe
```

This creates `server/dist/revit-mcp.exe`. The build stamps that version into
the executable and uses `LOCALAPPDATA` (or `HOME`) for the default local data
directory at runtime.

Verify the local artifact and generated manifest without uploading:

```powershell
npm run publish:update -- --no-publish
```

Print the plan, including the remote version check, without writing or
uploading anything:

```powershell
npm run publish:update -- --dry-run
```

Publish only after the local checks pass. This requires the configured SSH
alias `erp-server` and network access to the office server:

```powershell
npm run publish:update
```

The publisher refuses an equal or older version unless the exceptional
manifest-extension case is explicitly requested with
`--allow-same-version`. It computes SHA-512 digests as base64 and publishes,
in order, the server executable, the six AddIn zips, and `install.ps1`. Each
asset is uploaded under a dot-temporary name and moved into place; `latest.yml`
is uploaded and atomically moved last. The server retains the newest three
versions of each release asset. Never run a real publish as a verification
substitute for the dry-run or `--no-publish` paths when preparing a release.

## LAN Feed Contract

| Item | Contract |
| --- | --- |
| Feed URL | `http://172.16.20.5/opencode-updates/mcp-revit/win/` |
| Manifest | `latest.yml` |
| Manifest shape | `version: "<semver>"` and `files: [{ url, sha512 }, ...]` |
| Asset order | Server exe first, then Revit 2021-2026 zips, then `install.ps1` |
| Published assets | `revit-mcp-win-x64-<version>.exe`, `mcp-servers-for-revit-<version>-Revit<year>.zip` for each built year, and `install.ps1` |
| Remote path | `erp-server:/home/viet/opencode-updates/mcp-revit/win` |
| Retention | Newest three versions of each matching exe/zip asset; `latest.yml` and `install.ps1` remain current |
| Blockmap | None; this is a plain executable feed, not electron-updater |

The remote directory is expected to be served by nginx at the feed URL. The
nginx `/mcp-revit/` route is infrastructure outside this repository and must
remain parallel to the existing desktop route.

## Build AddIn Layouts

The solution's `DeployCommandSet` target copies command-set binaries and the
root `command.json` into the plugin layout. Build every release configuration
needed for the shipment; do not reuse stale `plugin/bin` output.

Revit 2020-2024 use .NET Framework 4.8 and MSBuild:

```powershell
msbuild mcp-servers-for-revit.sln -p:Configuration="Release R20" -restore
msbuild mcp-servers-for-revit.sln -p:Configuration="Release R21" -restore
msbuild mcp-servers-for-revit.sln -p:Configuration="Release R22" -restore
msbuild mcp-servers-for-revit.sln -p:Configuration="Release R23" -restore
msbuild mcp-servers-for-revit.sln -p:Configuration="Release R24" -restore
```

Revit 2025-2026 use .NET 8:

```powershell
dotnet build mcp-servers-for-revit.sln -c "Release R25"
dotnet build mcp-servers-for-revit.sln -c "Release R26"
```

Each successful build produces:

```text
plugin/bin/AddIn <year> Release R<year-last-two-digits>/
```

The deployable layout contains the `.addin` file at its root and
`revit_mcp_plugin/Commands/RevitMCPCommandSet/<year>/` with the command-set
assemblies. The CI-equivalent zip command is PowerShell:

```powershell
$version = (Get-Content server/package.json -Raw | ConvertFrom-Json).version
New-Item -ItemType Directory -Force release-assets | Out-Null
foreach ($year in 2021..2026) {
  $config = "Release R$($year.ToString().Substring(2))"
  $addin = "plugin/bin/AddIn $year $config"
  if (Test-Path $addin) {
    Compress-Archive -Path "$addin/*" -DestinationPath "release-assets/mcp-servers-for-revit-$version-Revit$year.zip"
  } else {
    Write-Warning "AddIn output not found: $addin"
  }
}
```

The workflow uses the same layout and naming pattern in
`.github/workflows/release.yml`.

### Build Distribution Kit

Run the repeatable kit builder from the repository root. By default it builds
R21-R24 with MSBuild, R25-R26 with `dotnet build`, and the server executable,
then creates or replaces `dist-<version>/` and `dist-<version>.zip`:

```powershell
./scripts/build-kit.ps1
```

To package already-built layouts and the server executable without running the
build sweep:

```powershell
./scripts/build-kit.ps1 -SkipBuilds
```

The script requires all six Revit 2021-2026 layouts, `server/dist/revit-mcp.exe`,
and `server/scripts/install.ps1`. It creates one zip per year with the layout
contents at the zip root, copies the versioned executable and installer, writes
`INSTALL.md`, and archives the kit. The resulting six zips and installer are
the assets required by the multi-asset LAN publisher.

### Revit 2020 limitation

Although the solution declares a `Release R20` configuration, the current
command set uses APIs unavailable to Revit 2020: `VisibleInViewFilter` in
`commandset/Services/DataExtraction/Grid/GridCollector.cs:116` and
`commandset/Services/DataExtraction/Register/LinkedDocumentContext.cs:131`,
and `Arc.IsClosed` in
`commandset/Services/DataExtraction/Register/RegisterCurveAdapter.cs:87`.
Do not label a release as supporting Revit 2020 until those compatibility
issues are fixed and its build succeeds. If R20 fails, report it and ship only
the successfully built year zips.

## Install for Colleagues

Close every Revit window before replacing the add-in. Extract the matching
year zip and copy its contents to:

```text
%AppData%\Autodesk\Revit\Addins\<year>\
```

Start Revit and choose **Always Load** if Revit asks about the add-in. The
server executable is a separate install at:

```text
%LOCALAPPDATA%\revit-mcp\revit-mcp.exe
```

Point an OpenCode MCP entry at the installed executable. OpenCode local MCP
configuration requires `type: "local"` and an array-valued `command`:

```json
{
  "mcp": {
    "mcp-server-for-revit": {
      "type": "local",
      "command": ["C:/Users/<you>/AppData/Local/revit-mcp/revit-mcp.exe"],
      "enabled": true,
      "timeout": 120000
    }
  }
}
```

Optional raw C# execution is not enabled by default. Add this environment only
when explicitly required and trusted:

```json
"environment": {
  "REVIT_MCP_ALLOW_RAW_CODE": "1"
}
```

Replace `<you>` with the Windows account name. Restart OpenCode after changing
its MCP configuration, and restart Revit after changing the AddIn files.

Verify a colleague's server installation from PowerShell:

```powershell
& "C:\Users\<you>\AppData\Local\revit-mcp\revit-mcp.exe" --version
& "C:\Users\<you>\AppData\Local\revit-mcp\revit-mcp.exe" upgrade
& "C:\Users\<you>\AppData\Local\revit-mcp\revit-mcp.exe" --upgrade
```

The two upgrade forms are equivalent immediate update checks. Confirm the
installed version with the `get_server_version` MCP tool; it should match the
executable version and intended release.

For a complete offline package, `scripts/build-install-package.ps1` remains
available for selected years and legacy clients. The LAN installer is the
supported colleague installation path:

```powershell
irm http://172.16.20.5/opencode-updates/mcp-revit/win/install.ps1 | iex
```

The installer verifies downloaded SHA-512 hashes, detects installed Revit
2021-2026 versions, skips a year when Revit is open, stages the server before
replacement, and treats MCP client configuration as best effort. Use
`-DryRun` to preview actions. Set `REVIT_MCP_INSTALL_ROOT` to redirect the
installation into a sandbox for testing. The Revit AddIn is not covered by the
server updater and still requires the matching AddIn zip.

## Updates and Field Policy

The packaged server checks the feed after startup and periodically thereafter;
checks are throttled to four hours. A newer executable is downloaded to
`%LOCALAPPDATA%\revit-mcp\updates\`, verified against the manifest SHA-512,
and applied by a detached helper after the running process exits. The current
executable is replaced with rollback handling for failures. The `upgrade`
command performs an immediate check.

Normal production configuration needs no update environment variables: the
feed URL is compiled into the executable. Optional overrides are:

```text
REVIT_MCP_UPDATE_SERVER=<http-or-https-feed-url>
REVIT_MCP_UPDATER=off
```

Use `REVIT_MCP_UPDATER=off` to disable network update activity. Use
`REVIT_MCP_UPDATE_SERVER` only for a controlled test feed. Raw C# execution is
separate and remains disabled unless `REVIT_MCP_ALLOW_RAW_CODE=1` is set; do
not enable it as part of normal installation.

Field updates are additive by policy: publish a strictly newer server version,
update the matching Revit-year AddIn zip manually, and communicate the two
version numbers together. Do not replace a running executable or Revit AddIn;
stop the client and Revit first. Windows file locks can otherwise leave a
partial manual update or cause the updater helper to wait and fail.

If tools appear stale after an AddIn update, restart Revit and the MCP client.
The plugin loads its private command-set copy from the installed AddIn layout;
copying only a DLL elsewhere does not update that copy. Keep the complete
private DLL dependency set and `command.json` together.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| `build-exe.ts` cannot create the executable | Bun is installed; run from `server/`; confirm `server/package.json` has the intended version. |
| Publish refuses the version | The feed already has an equal or newer semantic version; bump the version and rebuild. |
| Publish cannot read the feed | Confirm LAN access and that nginx serves `/opencode-updates/mcp-revit/win/`; HTTP 404 is treated as first publish, other errors stop publishing. |
| SSH publish fails | Confirm `ssh erp-server` works, host-key/authentication setup is valid, and `/home/viet/opencode-updates/mcp-revit/win` is writable. Do not work around host-key verification casually. |
| Download succeeds but update is not applied | Stop OpenCode/Claude clients that run the exe, then restart the client. Inspect `%LOCALAPPDATA%\revit-mcp\updates\` and retry. |
| Revit will not load the updated AddIn | Close Revit, unblock files downloaded from a zip, preserve the root `.addin` and the complete `revit_mcp_plugin` tree, then restart Revit. |
| New tools are missing | Verify the year-specific command-set DLL exists under `Commands/RevitMCPCommandSet/<year>/`; reinstall the complete matching zip and restart Revit. |
| No Revit 2020 zip | This is the documented current API compatibility limitation; do not substitute a newer-year binary. |

## Infrastructure Reference

The publisher is `server/scripts/publish-update.ts`; its package entry is
`publish:update`. The feed host is the SSH alias `erp-server`, with remote
directory `/home/viet/opencode-updates/mcp-revit/win`. nginx is maintained in
the update container, not in this repository; it must expose the remote
directory at the exact feed URL above.

The release workflow remains GitHub-based for AddIn zips and npm publishing.
The LAN feed is published manually over SSH and is not part of
`.github/workflows/release.yml`.
