namespace revit_mcp_plugin.Core
{
    public static class UpdateScript
    {
        public const string ApplyKit = @"
param([string]$Stage,[string]$Target,[string]$Pending,[string]$Log,[string]$Journal,[string]$Action,[int]$WatchPid,[int]$RetrySeconds,[int]$RetryDelayMilliseconds,[int]$LockSeconds)
$ErrorActionPreference = 'Stop'
$RetryDelayMilliseconds = 500
$WatchSeconds = 900
$MarkerName = '.swap-ready'
$Target = $Target.TrimEnd('\')
$Stage = $Stage.TrimEnd('\')
$backup = $Target + '.old'
$candidatePrefix = $Target + '.update-'
$scriptState = ''
if ($RetrySeconds -le 0) { $RetrySeconds = 60 }
if ($RetryDelayMilliseconds -le 0) { $RetryDelayMilliseconds = 500 }
if ($LockSeconds -le 0) { $LockSeconds = 120 }

function Write-KitLog([string]$Message) {
  try {
    $directory = [System.IO.Path]::GetDirectoryName($Log)
    if ($directory -and !(Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Path $directory -Force | Out-Null }
    Add-Content -LiteralPath $Log ((Get-Date -Format o) + ' ' + $Message)
  } catch { }
}

function Invoke-WithRetry([scriptblock]$Operation,[string]$Name) {
  $deadline = (Get-Date).AddSeconds($RetrySeconds)
  $attempt = 0
  while ($true) {
    $attempt++
    try { & $Operation | Out-Null; Write-KitLog ($Name + ' attempt ' + $attempt + ' succeeded'); return $true }
    catch {
      Write-KitLog ($Name + ' attempt ' + $attempt + ' failed: ' + $_.Exception.Message)
      if ((Get-Date) -ge $deadline) { return $false }
      Start-Sleep -Milliseconds $RetryDelayMilliseconds
    }
  }
}

function Move-KitDirectory([string]$Source,[string]$Destination,[string]$Name) {
  return Invoke-WithRetry ([scriptblock]{
    if (Test-Path -LiteralPath $Destination) { throw 'the destination already exists' }
    Move-Item -LiteralPath $Source -Destination $Destination -ErrorAction Stop
  }) $Name
}

function Move-KitFile([string]$Source,[string]$Destination,[string]$Name) {
  return Invoke-WithRetry ([scriptblock]{ Move-Item -LiteralPath $Source -Destination $Destination -Force -ErrorAction Stop }) $Name
}

function Remove-KitBestEffort([string]$Path,[string]$Name) {
  if (!(Test-Path -LiteralPath $Path)) { return $false }
  try { Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop; Write-KitLog ($Name + ' removed'); return $true }
  catch { Write-KitLog ($Name + ' retained: ' + $_.Exception.Message); return $false }
}

function Write-KitJournal([string]$State,[string]$Candidate) {
  $script:scriptState = $State
  try {
    $directory = [System.IO.Path]::GetDirectoryName($Journal)
    if ($directory -and !(Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Path $directory -Force | Out-Null }
    $content = @(
      ('state=' + $State),
      ('target=' + $Target),
      ('backup=' + $backup),
      ('candidate=' + $Candidate),
      ('updated=' + (Get-Date -Format o))
    )
    Set-Content -LiteralPath $Journal -Value $content -Encoding UTF8
  } catch { }
}

function Get-KitJournalState {
  if (!(Test-Path -LiteralPath $Journal)) { return '' }
  $line = Get-Content -LiteralPath $Journal | Select-String -Pattern '^state=' | Select-Object -First 1
  if (!$line) { return '' }
  return ($line -replace '^state=', '').Trim()
}

function Get-KitCandidates {
  $parent = [System.IO.Path]::GetDirectoryName($Target)
  $leaf = [System.IO.Path]::GetFileName($Target)
  if (!$parent -or !(Test-Path -LiteralPath $parent)) { return @() }
  $prefix = $leaf + '.update-'
  $found = @()
  foreach ($directory in (Get-ChildItem -LiteralPath $parent -Directory -ErrorAction SilentlyContinue)) {
    if ($directory.Name.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) { $found += $directory.FullName }
  }
  return $found
}

function Test-KitComplete([string]$Path) { return (Test-Path -LiteralPath (Join-Path $Path $MarkerName)) }
function Test-KitTargetHealthy { return (Test-Path -LiteralPath (Join-Path $Target 'RevitMCPPlugin.dll')) }

function Invoke-KitRecovery {
  $targetExists = Test-Path -LiteralPath $Target
  $backupExists = Test-Path -LiteralPath $backup
  $candidates = @(Get-KitCandidates)
  $completeCandidate = ''
  foreach ($candidate in $candidates) { if (Test-KitComplete $candidate) { $completeCandidate = $candidate; break } }
  if (!$targetExists) {
    if ($backupExists) {
      Write-KitLog 'recovery: restoring the previous add-in from the backup'
      if (Move-KitDirectory $backup $Target 'recovery move the backup to the target') { Write-KitLog 'recovery: the previous add-in was restored'; return $true }
      Write-KitLog 'recovery: the backup was kept for a later attempt'
      return $false
    }
    if ($completeCandidate) {
      Write-KitLog 'recovery: promoting the completed candidate to the target'
      if (Move-KitDirectory $completeCandidate $Target 'recovery move the candidate to the target') { Write-KitLog 'recovery: the candidate was promoted'; return $true }
      Write-KitLog 'recovery: the candidate was kept for a later attempt'
      return $false
    }
    Write-KitLog 'recovery: no target, no backup and no completed candidate were found'
    return $false
  }
  if (!(Test-KitTargetHealthy)) {
    $restoreSource = ''
    if ($backupExists) { $restoreSource = $backup }
    elseif ($completeCandidate) { $restoreSource = $completeCandidate }
    if ($restoreSource -eq '') {
      Write-KitLog 'recovery: the target is incomplete and no backup or completed candidate is available'
      return $false
    }
    $broken = $Target + '.broken-' + [guid]::NewGuid().ToString('N')
    $movedAside = Move-KitDirectory $Target $broken 'recovery move the incomplete target aside'
    if (!$movedAside) { $movedAside = Remove-KitBestEffort $Target 'recovery remove the incomplete target' }
    if ($movedAside) {
      if (Move-KitDirectory $restoreSource $Target 'recovery restore the known-good add-in') {
        Write-KitLog 'recovery: the known-good add-in was restored'
        [void](Remove-KitBestEffort $broken 'recovery incomplete target')
        return $true
      }
      Write-KitLog 'recovery: the known-good add-in could not be moved into place and was kept'
      return $false
    }
    Write-KitLog 'recovery: the incomplete target could not be replaced and the known-good copy was kept'
    return $false
  }
  if ($backupExists) { [void](Remove-KitBestEffort $backup 'recovery stale backup') }
  foreach ($candidate in $candidates) { [void](Remove-KitBestEffort $candidate 'recovery stale candidate') }
  Write-KitLog 'recovery: the target is healthy and the leftover artifacts were cleaned'
  return $true
}

if ($WatchPid -gt 0) {
  $watchDeadline = (Get-Date).AddSeconds($WatchSeconds)
  while ((Get-Process -Id $WatchPid -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $watchDeadline)) { Start-Sleep -Seconds 2 }
  if (Get-Process -Id $WatchPid -ErrorAction SilentlyContinue) {
    Write-KitLog 'watchdog: the swap process was still running when the watch window closed'
    exit 0
  }
  $state = Get-KitJournalState
  Write-KitLog ('watchdog: the swap process exited with the journal state ' + $state)
  if ($state -ne 'completed') { [void](Invoke-KitRecovery) }
  exit 0
}

try {
  Write-KitLog ('kit helper started for the target ' + $Target + ' with the action ' + $Action)
  if ($Action -ne 'apply') {
    $recovered = Invoke-KitRecovery
    if ($recovered) { Write-KitJournal 'recovered' '' }
    Write-KitLog 'the recovery pass finished'
    exit 0
  }
  $lockDeadline = (Get-Date).AddSeconds($LockSeconds)
  $dll = Join-Path $Target 'RevitMCPPlugin.dll'
  while ($true) {
    $locked = $false
    try { if (Test-Path -LiteralPath $dll) { $stream = [IO.File]::Open($dll, 'Open', 'ReadWrite', 'None'); $stream.Dispose() } }
    catch { $locked = $true }
    if (!$locked) { break }
    if ((Get-Date) -ge $lockDeadline) { Write-KitLog 'the add-in dll stayed locked'; throw 'The add-in dll remained locked' }
    Start-Sleep -Seconds 1
  }
  $candidate = $candidatePrefix + [guid]::NewGuid().ToString('N')
  New-Item -ItemType Directory -Path $candidate -Force | Out-Null
  $seeded = Invoke-WithRetry ([scriptblock]{ Copy-Item -Path (Join-Path $Target '*') -Destination $candidate -Recurse -Force -ErrorAction Stop }) 'copy the current add-in into the candidate'
  if (!$seeded) { [void](Remove-KitBestEffort $candidate 'abandoned candidate'); throw 'The current add-in could not be copied into the candidate' }
  $stageRoot = (Resolve-Path -LiteralPath $Stage).ProviderPath.TrimEnd('\')
  foreach ($file in (Get-ChildItem -LiteralPath $stageRoot -Recurse -File)) {
    $relative = $file.FullName.Substring($stageRoot.Length).TrimStart('\')
    $destination = Join-Path $candidate $relative
    New-Item -ItemType Directory -Path ([System.IO.Path]::GetDirectoryName($destination)) -Force | Out-Null
    $temporary = $destination + '.new'
    Copy-Item -LiteralPath $file.FullName -Destination $temporary -Force
    if (!(Move-KitFile $temporary $destination ('commit the staged file ' + $relative))) { throw ('Unable to commit the staged file ' + $relative) }
  }
  Set-Content -LiteralPath (Join-Path $candidate $MarkerName) -Value 'ready' -Encoding UTF8
  Write-KitJournal 'swapping' $candidate
  $watch = '-NoProfile -ExecutionPolicy Bypass -File ' + [char]34 + $PSCommandPath + [char]34 + ' -Target ' + [char]34 + $Target + [char]34 + ' -Log ' + [char]34 + $Log + [char]34 + ' -Journal ' + [char]34 + $Journal + [char]34 + ' -WatchPid ' + $PID + ' -RetrySeconds ' + $RetrySeconds + ' -RetryDelayMilliseconds ' + $RetryDelayMilliseconds
  try { Start-Process -FilePath 'powershell.exe' -ArgumentList $watch -WindowStyle Hidden | Out-Null } catch { Write-KitLog ('the watchdog could not be started: ' + $_.Exception.Message) }
  if (Test-Path -LiteralPath $backup) { throw ('An older backup still exists at ' + $backup) }
  $movedTarget = Move-KitDirectory $Target $backup 'move the target to the backup'
  if (!$movedTarget) {
    Write-KitJournal 'failed' $candidate
    [void](Remove-KitBestEffort $candidate 'abandoned candidate')
    throw 'The current add-in could not be moved to the backup'
  }
  $movedCandidate = Move-KitDirectory $candidate $Target 'move the candidate to the target'
  if (!$movedCandidate) {
    Write-KitLog 'the candidate could not be moved into place; rolling back to the backup'
    if (Move-KitDirectory $backup $Target 'rollback the backup to the target') {
      Write-KitJournal 'rolled-back' $candidate
      [void](Remove-KitBestEffort $candidate 'abandoned candidate')
      throw 'The candidate move failed; the previous add-in was restored'
    }
    Write-KitJournal 'recovery-required' $candidate
    throw ('The candidate move and the rollback both failed; the previous add-in is kept at ' + $backup)
  }
  [void](Remove-KitBestEffort (Join-Path $Target $MarkerName) 'applied marker')
  [void](Remove-KitBestEffort $backup 'completed backup')
  if ($Pending) { Remove-Item -LiteralPath $Pending -Force -ErrorAction SilentlyContinue }
  Write-KitJournal 'completed' $candidate
  Write-KitLog 'the staged kit was applied'
} catch {
  Write-KitLog ('the kit helper failed: ' + $_.Exception.Message)
  if ($scriptState -eq '') { Write-KitJournal 'failed' '' }
  exit 1
}
";
    }
}
