<#
.SYNOPSIS
    Builds an offline install package (plugin + command set for each Revit year,
    standalone revit-mcp.exe, installer) to copy to another PC.

.EXAMPLE
    ./scripts/build-install-package.ps1
    ./scripts/build-install-package.ps1 -Years 2025,2026 -NoBuild
#>
param(
    [ValidatePattern('^20\d\d$')]
    [string[]]$Years = @('2022', '2023', '2024', '2025', '2026'),
    [string]$Out,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Out) { $Out = Join-Path $root 'dist' }

$commit = (git -C $root rev-parse --short HEAD).Trim()
$branch = (git -C $root rev-parse --abbrev-ref HEAD).Trim()
$dirty = if (git -C $root status --porcelain -- plugin commandset server/src command.json) { '-dirty' } else { '' }
$name = "revit-mcp-install-$(Get-Date -Format 'yyyyMMdd')-$commit$dirty"

if (-not $NoBuild) {
    # Build the projects, not the solution: the test projects need the .NET 10 SDK
    foreach ($year in $Years) {
        $config = "Release R$($year.Substring(2))"
        foreach ($project in 'commandset/RevitMCPCommandSet.csproj', 'plugin/RevitMCPPlugin.csproj') {
            Write-Host "Building $project ($config)..." -ForegroundColor Cyan
            dotnet build "$root/$project" -c $config --nologo -v quiet
            if ($LASTEXITCODE -ne 0) { throw "Build failed: $project $config" }
        }
    }
    Write-Host 'Building revit-mcp.exe...' -ForegroundColor Cyan
    Push-Location "$root/server"
    try { bun scripts/build-exe.ts; if ($LASTEXITCODE -ne 0) { throw 'revit-mcp.exe build failed' } }
    finally { Pop-Location }
}

$staging = Join-Path $Out $name
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path "$staging/addins", "$staging/server" | Out-Null

foreach ($year in $Years) {
    $addinDir = "$root/plugin/bin/AddIn $year Release R$($year.Substring(2))"
    if (-not (Test-Path "$addinDir/revit_mcp_plugin/Commands/RevitMCPCommandSet/$year/RevitMCPCommandSet.dll")) {
        throw "Missing build output for Revit ${year}: $addinDir"
    }
    New-Item -ItemType Directory -Path "$staging/addins/$year" | Out-Null
    Copy-Item "$addinDir/*" "$staging/addins/$year" -Recurse
    # Logs and per-user settings from local test runs do not belong in the package
    Get-ChildItem "$staging/addins/$year" -Recurse -Include 'commandRegistry.json', 'update.json', '*.log' |
        Remove-Item -Force
    Remove-Item "$staging/addins/$year/revit_mcp_plugin/Logs" -Recurse -Force -ErrorAction SilentlyContinue
}

Copy-Item "$root/server/dist/revit-mcp.exe" "$staging/server"
Copy-Item "$root/command.json" $staging
Copy-Item "$PSScriptRoot/package/*" $staging
@(
    "Branch : $branch"
    "Commit : $commit$dirty"
    "Built  : $((Get-Date).ToString('yyyy-MM-dd HH:mm'))"
    "Revit  : $($Years -join ', ')"
) | Set-Content "$staging/version.txt"

$zip = "$staging.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$staging/*" -DestinationPath $zip
Write-Host "`nPackage: $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)" -ForegroundColor Green
