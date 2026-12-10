param([switch]$DryRun)

$ErrorActionPreference = "Stop"
$feed = if ($env:REVIT_MCP_FEED_URL) { $env:REVIT_MCP_FEED_URL.TrimEnd('/') + "/" } else { "http://172.16.20.5/opencode-updates/mcp-revit/win/" }
$sandbox = if ($env:REVIT_MCP_INSTALL_ROOT) { $env:REVIT_MCP_INSTALL_ROOT } elseif ($env:INSTALL_ROOT) { $env:INSTALL_ROOT } else { $null }
$localAppData = if ($sandbox) { Join-Path $sandbox "LocalAppData" } else { $env:LOCALAPPDATA }
$appData = if ($sandbox) { Join-Path $sandbox "AppData" } else { $env:APPDATA }
$userProfile = if ($sandbox) { Join-Path $sandbox "UserProfile" } else { $env:USERPROFILE }
$serverRoot = Join-Path $localAppData "revit-mcp"
$exePath = Join-Path $serverRoot "revit-mcp.exe"
$configPath = Join-Path $userProfile ".config\opencode\opencode.jsonc"
$summaryRows = New-Object System.Collections.Generic.List[object]

function Get-FeedText([string]$name) { (Invoke-WebRequest -UseBasicParsing -Uri ($feed + $name)).Content }
function Get-Hash([string]$file) {
    $sha = [Security.Cryptography.SHA512]::Create()
    try { [Convert]::ToBase64String($sha.ComputeHash([IO.File]::ReadAllBytes($file))) } finally { $sha.Dispose() }
}
function Ensure-Hash([string]$file, [string]$expected) {
    if ((Get-Hash $file) -ne $expected) { throw "SHA-512 verification failed for $file" }
}
function Download-File([string]$url, [string]$destination) {
    $bits = Get-Command Start-BitsTransfer -ErrorAction SilentlyContinue
    if ($bits) {
        try {
            Start-BitsTransfer -Source $url -Destination $destination -Priority Foreground -ErrorAction Stop
            return
        } catch {
            Write-Warning "BITS download failed for $url; trying curl.exe. $($_.Exception.Message)"
            Remove-Item -LiteralPath $destination -Force -ErrorAction SilentlyContinue
        }
    }

    $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
    if ($curl) {
        & $curl.Source --fail --location --retry 3 --retry-delay 2 --connect-timeout 15 --max-time 600 --output $destination $url
        if ($LASTEXITCODE -eq 0) { return }
        Write-Warning "curl.exe download failed for $url with exit code $LASTEXITCODE; trying HttpClient."
        Remove-Item -LiteralPath $destination -Force -ErrorAction SilentlyContinue
    }

    Add-Type -AssemblyName System.Net.Http
    $client = New-Object System.Net.Http.HttpClient
    try {
        $client.Timeout = [TimeSpan]::FromMinutes(10)
        $response = $client.GetAsync($url, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        $response.EnsureSuccessStatusCode()
        $stream = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
        try {
            $output = [IO.File]::Open($destination, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $stream.CopyTo($output) } finally { $output.Dispose() }
        } finally { $stream.Dispose() }
    } finally { $client.Dispose() }
}
function Download-Verified([string]$name, [string]$hash, [string]$destination) {
    if ($DryRun) { Write-Host "Would download $name to $destination"; return }
    $parent = Split-Path $destination -Parent
    $partial = "$destination.part"
    New-Item -ItemType Directory -Force -Path $parent | Out-Null
    Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue
    try {
        Download-File ($feed + $name) $partial
        Ensure-Hash $partial $hash
        Move-Item -LiteralPath $partial -Destination $destination -Force
    } finally {
        Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue
    }
}
function Get-ManifestValue([string]$manifest, [string]$name) {
    $escaped = [Regex]::Escape($name)
    $pattern = '(?ms)-\s+url:\s*["'']?' + $escaped + '["'']?\s*\r?\n\s+sha512:\s*([^\r\n]+)'
    $match = [Regex]::Match($manifest, $pattern)
    if (!$match.Success) { throw "latest.yml has no hash for $name" }
    return $match.Groups[1].Value.Trim().Trim([char]39, [char]34)
}
function Get-RevitYears {
    $years = @()
    $found2020 = $false
    if ($env:REVIT_MCP_INSTALL_YEARS) {
        $years = $env:REVIT_MCP_INSTALL_YEARS -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ -match '^(2021|2022|2023|2024|2025|2026)$' }
        Write-Host "Using REVIT_MCP_INSTALL_YEARS test hook: $($years -join ', ')"
        return @($years | Select-Object -Unique)
    }
    foreach ($root in @("HKLM:\SOFTWARE\Autodesk\Revit", "HKLM:\SOFTWARE\WOW6432Node\Autodesk\Revit")) {
        if (Test-Path $root) { $years += Get-ChildItem $root | ForEach-Object { $_.PSChildName }; if ($years -contains "2020") { $found2020 = $true } }
    }
    if ($found2020) { Write-Warning "Revit 2020 detected; this feed has no Revit 2020 add-in and it will be skipped." }
    $supported = @($years | Where-Object { $_ -match '^(2021|2022|2023|2024|2025|2026)$' } | Select-Object -Unique | Sort-Object)
    if (!$supported.Count) { Write-Warning "No supported Revit 2021-2026 installation detected; add-ins will be skipped." }
    return $supported
}
function Patch-Config {
    $dir = Split-Path $configPath -Parent
    if (!(Test-Path $configPath)) {
        Write-Host "No existing revit MCP entry. Add this to ${configPath}:"
        Write-Host ('"revit": { "type": "local", "command": ["' + ($exePath -replace '\\','/') + '"] }')
        return "missing"
    }
    $backup = "$configPath.$(Get-Date -Format yyyyMMddHHmmss).bak"
    Copy-Item $configPath $backup
    try {
        $text = [IO.File]::ReadAllText($configPath)
        $pattern = '(?ms)(["'']revit["'']\s*:\s*\{.*?["'']command["'']\s*:\s*\[)\s*[^\]]*(\])'
        $replacement = '$1"' + ($exePath -replace '\\','/') + '"$2'
        $updated = [Regex]::Replace($text, $pattern, $replacement, 1)
        if ($updated -eq $text) { throw "Could not find an existing revit MCP command array" }
        [IO.File]::WriteAllText($configPath, $updated)
        return "patched"
    } catch {
        Copy-Item $backup $configPath -Force
        Write-Warning "Config update failed; restored $configPath from $backup. $($_.Exception.Message)"
        return "failed (restored backup)"
    }
}

try {
Write-Host "mcp-revit installer feed: $feed"
$manifestText = Get-FeedText "latest.yml"
$version = ([Regex]::Match($manifestText, '(?m)^version:\s*([^\r\n]+)').Groups[1].Value).Trim()
if (!$version) { throw "latest.yml is missing version" }
$exeName = "revit-mcp-win-x64-$version.exe"
$exeHash = Get-ManifestValue $manifestText $exeName
$zipAssets = @()
$years = @(Get-RevitYears)
foreach ($year in $years) { $zipAssets += @{ Year = $year; Name = "mcp-servers-for-revit-$version-Revit$year.zip"; Hash = Get-ManifestValue $manifestText "mcp-servers-for-revit-$version-Revit$year.zip" } }

if ($DryRun) { Write-Host "Dry run: version $version; detected Revit years: $($years -join ', ')" }
$temp = Join-Path ([IO.Path]::GetTempPath()) "revit-mcp-install-$version.exe"
Download-Verified $exeName $exeHash $temp
$serverAction = if ($DryRun) { "dry run: would install $exePath" } else { $null }
if (!$DryRun) {
    New-Item -ItemType Directory -Force -Path $serverRoot | Out-Null
    $running = Get-Process -Name "revit-mcp" -ErrorAction SilentlyContinue
    if ($running) {
        $updates = Join-Path $serverRoot "updates"
        New-Item -ItemType Directory -Force -Path $updates | Out-Null
        $staged = Join-Path $updates $exeName
        Move-Item $temp $staged -Force
        @{ version = $version; sha512 = $exeHash; path = $staged; stagedAt = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() } | ConvertTo-Json -Compress | Set-Content (Join-Path $updates "pending.json")
        Write-Host "mcp-revit is running; packaged exe $version will apply when it exits."
        $serverAction = "staged $version (running process)"
    } else { Move-Item $temp $exePath -Force; Write-Host "Installed $exePath"; $serverAction = "installed $version" }
}
$summaryRows.Add([pscustomobject]@{ Component = "server"; Action = $serverAction })

foreach ($item in $zipAssets) {
    if (Get-Process -Name "Revit" -ErrorAction SilentlyContinue) {
        Write-Warning "Revit.exe is running; skipped Revit $($item.Year) add-in"
        $summaryRows.Add([pscustomobject]@{ Component = "Revit $($item.Year)"; Action = "skipped (Revit.exe running)" })
        continue
    }
    $zip = Join-Path ([IO.Path]::GetTempPath()) $item.Name
    Download-Verified $item.Name $item.Hash $zip
    if (!$DryRun) {
        $target = Join-Path $appData "Autodesk\Revit\Addins\$($item.Year)"
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        Expand-Archive -Path $zip -DestinationPath $target -Force
    }
    $summaryRows.Add([pscustomobject]@{ Component = "Revit $($item.Year)"; Action = if ($DryRun) { "dry run: would install" } else { "installed/updated" } })
}
if (!$DryRun) { $configAction = Patch-Config } else { $configAction = "dry run: not changed" }
$summaryRows.Add([pscustomobject]@{ Component = "config"; Action = $configAction })
Write-Host "`nInstall summary:"
$summaryRows | Format-Table -AutoSize | Out-String | Write-Host
Write-Host "Installer complete. REVIT_MCP_UPDATER=off does not disable this installer; it only disables background update checks."
Write-Host "INSTALL OK"
exit 0
} catch {
    Write-Error ("INSTALL FAILED: " + $_.Exception.Message)
    exit 1
}
