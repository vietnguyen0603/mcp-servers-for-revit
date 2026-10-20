<#
.SYNOPSIS
    Installs the Revit MCP plugin and the standalone MCP server on this PC.

.DESCRIPTION
    - Copies the plugin + command set into %AppData%\Autodesk\Revit\Addins\<year>
      for every packaged Revit version installed here (or the ones in -Years)
    - Enables every command in command.json (keeps commands you disabled before)
    - Copies revit-mcp.exe to %LocalAppData%\revit-mcp
    - Registers the server as "revit" in Claude Code and Claude Desktop, if present

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File install.ps1
    powershell -ExecutionPolicy Bypass -File install.ps1 -Years 2025,2026
#>
param(
    [ValidatePattern('^20\d\d$')]
    [string[]]$Years,
    [string]$ServerName = 'revit',
    [switch]$SkipClientConfig
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Write-Step($text) { Write-Host "`n$text" -ForegroundColor Cyan }

if (Get-Process -Name Revit -ErrorAction SilentlyContinue) {
    throw 'Revit is running. Close every Revit window and run the installer again.'
}

# Files from a downloaded zip carry the internet mark; .NET Framework Revit refuses to load them
Get-ChildItem $here -Recurse -File | Unblock-File

# --- Revit plugin ---------------------------------------------------------
$packaged = Get-ChildItem (Join-Path $here 'addins') -Directory | ForEach-Object Name
if (-not $Years) {
    $Years = $packaged | Where-Object {
        (Test-Path "$env:ProgramFiles\Autodesk\Revit $_\Revit.exe") -or
        (Test-Path "$env:AppData\Autodesk\Revit\Addins\$_")
    }
    if (-not $Years) { throw "No Revit $($packaged -join '/') found. Pass -Years to install anyway." }
}

$commandJson = Get-Content (Join-Path $here 'command.json') -Raw | ConvertFrom-Json

foreach ($year in $Years) {
    if ($packaged -notcontains $year) { Write-Warning "Revit $year is not in this package, skipped"; continue }
    Write-Step "Revit ${year}: installing plugin"

    $source = Join-Path $here "addins\$year"
    $addins = "$env:AppData\Autodesk\Revit\Addins\$year"
    $pluginDir = Join-Path $addins 'revit_mcp_plugin'
    $registryPath = Join-Path $pluginDir 'Commands\commandRegistry.json'
    $updatePath = Join-Path $pluginDir 'update.json'

    # Keep the user's command choices and shared-server setting across reinstalls
    $oldRegistry = if (Test-Path $registryPath) { Get-Content $registryPath -Raw | ConvertFrom-Json } else { $null }
    $oldUpdate = if (Test-Path $updatePath) { [IO.File]::ReadAllText($updatePath) } else { $null }

    New-Item -ItemType Directory -Force -Path $addins | Out-Null
    if (Test-Path $pluginDir) { Remove-Item $pluginDir -Recurse -Force }
    Copy-Item "$source\*" $addins -Recurse -Force
    if ($oldUpdate) { [IO.File]::WriteAllText($updatePath, $oldUpdate, $utf8) }

    $disabled = @()
    if ($oldRegistry) {
        $disabled = @($oldRegistry.Commands | Where-Object { -not $_.enabled } | ForEach-Object commandName)
    }
    $commands = foreach ($c in $commandJson.commands) {
        [ordered]@{
            commandName            = $c.commandName
            assemblyPath           = "RevitMCPCommandSet\{VERSION}\$($c.assemblyPath)"
            enabled                = $disabled -notcontains $c.commandName
            supportedRevitVersions = @($year)
            developer              = $commandJson.developer
            description            = $c.description
        }
    }
    $registry = [ordered]@{ Commands = @($commands) }
    [IO.File]::WriteAllText($registryPath, ($registry | ConvertTo-Json -Depth 6), $utf8)
    $on = @($commands | Where-Object { $_.enabled }).Count
    Write-Host "  $addins  ($on of $($commands.Count) commands enabled)"
}

# --- MCP server -----------------------------------------------------------
Write-Step 'Installing MCP server'
$serverDir = Join-Path $env:LocalAppData 'revit-mcp'
$exe = Join-Path $serverDir 'revit-mcp.exe'
# A running copy (started by Claude) locks the exe; Claude restarts it on demand
Get-Process -Name revit-mcp -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
Start-Sleep -Milliseconds 500
New-Item -ItemType Directory -Force -Path $serverDir | Out-Null
Copy-Item (Join-Path $here 'server\revit-mcp.exe') $exe -Force
Write-Host "  $exe"

# --- AI clients -----------------------------------------------------------
if (-not $SkipClientConfig) {
    $claude = Get-Command claude -ErrorAction SilentlyContinue
    if ($claude) {
        Write-Step "Registering '$ServerName' in Claude Code"
        & claude mcp remove $ServerName -s user 2>$null | Out-Null
        & claude mcp add $ServerName -s user -- $exe
    }

    $desktopDir = Join-Path $env:AppData 'Claude'
    if (Test-Path $desktopDir) {
        Write-Step "Registering '$ServerName' in Claude Desktop"
        $configPath = Join-Path $desktopDir 'claude_desktop_config.json'
        $config = if (Test-Path $configPath) { Get-Content $configPath -Raw | ConvertFrom-Json } else { $null }
        if (-not $config) { $config = [pscustomobject]@{} }
        if (-not $config.PSObject.Properties['mcpServers']) {
            $config | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{})
        }
        $entry = [pscustomobject]@{ command = $exe; args = @() }
        $config.mcpServers | Add-Member -NotePropertyName $ServerName -NotePropertyValue $entry -Force
        if (Test-Path $configPath) { Copy-Item $configPath "$configPath.bak" -Force }
        [IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json -Depth 20), $utf8)
        Write-Host "  $configPath (backup: claude_desktop_config.json.bak)"
    }

    if (-not $claude -and -not (Test-Path $desktopDir)) {
        Write-Warning "Neither Claude Code nor Claude Desktop found. Point your MCP client at: $exe"
    }
}

Write-Host "`nDone. Start Revit (click 'Always Load' if asked), then restart Claude." -ForegroundColor Green
