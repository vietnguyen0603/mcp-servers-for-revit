<#
.SYNOPSIS
    Builds the versioned colleague distribution kit.

.EXAMPLE
    ./scripts/build-kit.ps1
    ./scripts/build-kit.ps1 -SkipBuilds
#>
param(
    [switch]$SkipBuilds
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$server = Join-Path $root 'server'
$packagePath = Join-Path $server 'package.json'
$version = (Get-Content $packagePath -Raw | ConvertFrom-Json).version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Missing version in $packagePath"
}

if (-not $SkipBuilds) {
    Push-Location $root
    try {
        foreach ($year in 2021..2024) {
            $configuration = "Release R$($year.ToString().Substring(2))"
            Write-Host "Building $configuration..." -ForegroundColor Cyan
            & msbuild mcp-servers-for-revit.sln -p:Configuration=$configuration -restore
            if ($LASTEXITCODE -ne 0) { throw "MSBuild failed for $configuration" }
        }

        foreach ($year in 2025..2026) {
            $configuration = "Release R$($year.ToString().Substring(2))"
            Write-Host "Building $configuration..." -ForegroundColor Cyan
            & dotnet build mcp-servers-for-revit.sln -c $configuration
            if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $configuration" }
        }
    }
    finally {
        Pop-Location
    }

    Push-Location $server
    try {
        Write-Host 'Building server executable...' -ForegroundColor Cyan
        & bun scripts/build-exe.ts
        if ($LASTEXITCODE -ne 0) { throw 'Server executable build failed' }
    }
    finally {
        Pop-Location
    }
}

$kit = Join-Path $root "dist-$version"
$kitZip = "$kit.zip"
$exe = Join-Path $server 'dist/revit-mcp.exe'
$installer = Join-Path $server 'scripts/install.ps1'

if (-not (Test-Path $exe -PathType Leaf)) {
    throw "Missing $exe; build the server executable first"
}
if (-not (Test-Path $installer -PathType Leaf)) {
    throw "Missing $installer; the LAN installer must be available before building the kit"
}

if (Test-Path $kit) { Remove-Item $kit -Recurse -Force }
if (Test-Path $kitZip) { Remove-Item $kitZip -Force }
New-Item -ItemType Directory -Path $kit | Out-Null

foreach ($year in 2021..2026) {
    $configuration = "Release R$($year.ToString().Substring(2))"
    $addin = Join-Path $root "plugin/bin/AddIn $year $configuration"
    if (-not (Test-Path $addin -PathType Container)) {
        throw "Missing Revit $year layout: $addin"
    }

    $zipName = "mcp-servers-for-revit-$version-Revit$year.zip"
    Compress-Archive -Path (Join-Path $addin '*') -DestinationPath (Join-Path $kit $zipName)
}

Copy-Item $exe (Join-Path $kit "revit-mcp-win-x64-$version.exe")
Copy-Item $installer (Join-Path $kit 'install.ps1')

$years = (2021..2026) -join ', '
@"
# mcp-revit $version distribution kit

## Recommended installation

On a Windows machine with Revit 2021-2026 installed, close Revit and run:

```powershell
irm http://172.16.20.5/opencode-updates/mcp-revit/win/install.ps1 | iex
```

The installer detects installed Revit years, verifies SHA-512 hashes, stages the
server executable, and installs the matching AddIn layouts. Use `-DryRun` to
preview the work, or set `REVIT_MCP_INSTALL_ROOT` for a sandbox installation.

## Manual fallback

1. Close Revit completely.
2. Extract the matching `mcp-servers-for-revit-$version-Revit<year>.zip` contents into `%AppData%\Autodesk\Revit\Addins\<year>\`.
3. Copy `revit-mcp-win-x64-$version.exe` to `%LOCALAPPDATA%\revit-mcp\revit-mcp.exe`.
4. Point the MCP client at the installed executable and restart it.

The LAN feed updates the server executable only. The Revit AddIn remains a
manual update via its year-specific zip.

This kit contains Revit layouts for: $years.
"@ | Set-Content (Join-Path $kit 'INSTALL.md') -Encoding UTF8

Compress-Archive -Path (Join-Path $kit '*') -DestinationPath $kitZip
Write-Host "Created $kitZip" -ForegroundColor Green
