param(
  [ValidateSet('status', 'save', 'deploy', 'rollback', 'release')]
  [string]$Action = 'status',
  [string]$Message = '',
  [string]$Version = '',
  [string]$Ref = '',
  [string]$TargetDir = (Join-Path ([Environment]::GetFolderPath('Desktop')) 'PriceMemoDesktop'),
  [switch]$Push,
  [switch]$DeployDesktop,
  [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$verifyScript = Join-Path $PSScriptRoot 'verify.ps1'
$buildScript = Join-Path $PSScriptRoot 'build.ps1'
$distDir = Join-Path $repoRoot 'dist\PriceMemoDesktop'

function Invoke-Git {
  param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$GitArgs
  )
  $out = & git -C $repoRoot @GitArgs
  if ($LASTEXITCODE -ne 0) {
    throw "git $($GitArgs -join ' ') failed with exit code $LASTEXITCODE"
  }
  return $out
}

function Get-FileSha256OrMissing {
  param([string]$Path)
  if (-not (Test-Path -LiteralPath $Path)) {
    return 'MISSING'
  }
  return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Copy-FileAtomic {
  param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$Destination
  )
  $destParent = Split-Path -Parent $Destination
  if (-not (Test-Path -LiteralPath $destParent)) {
    New-Item -ItemType Directory -Path $destParent -Force | Out-Null
  }
  $tmp = "$Destination.tmp"
  [IO.File]::Copy($Source, $tmp, $true)
  Move-Item -LiteralPath $tmp -Destination $Destination -Force
}

function Stop-PriceMemoProcess {
  param([string]$ResolvedTargetDir)
  $expectedExe = [IO.Path]::GetFullPath((Join-Path $ResolvedTargetDir 'PriceMemoRSS.exe'))
  $procs = @(Get-Process -Name 'PriceMemoRSS' -ErrorAction SilentlyContinue)
  foreach ($p in $procs) {
    $procPath = $null
    try { $procPath = $p.Path } catch { }
    if ($procPath -and ([IO.Path]::GetFullPath($procPath) -ne $expectedExe)) {
      continue
    }
    Write-Host "Stopping PriceMemoRSS PID $($p.Id)..."
    try { [void]$p.CloseMainWindow() } catch { }
    $deadline = (Get-Date).AddSeconds(3)
    while ((Get-Date) -lt $deadline) {
      if ($p.HasExited) { break }
      Start-Sleep -Milliseconds 150
      $p.Refresh()
    }
    if (-not $p.HasExited) {
      Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }
  }
  Start-Sleep -Milliseconds 500
}

function Start-AndVerifyPriceMemo {
  param([string]$ResolvedTargetDir)
  $exePath = Join-Path $ResolvedTargetDir 'PriceMemoRSS.exe'
  if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Executable missing after deploy/rollback: $exePath"
  }
  $proc = Start-Process -FilePath $exePath -WorkingDirectory $ResolvedTargetDir -PassThru
  $deadline = (Get-Date).AddSeconds(10)
  $responding = $false
  while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 300
    $proc.Refresh()
    if ($proc.HasExited) {
      throw "PriceMemoRSS exited prematurely with code $($proc.ExitCode)"
    }
    if ($proc.Responding) {
      $responding = $true
      break
    }
  }
  if (-not $responding) {
    throw "PriceMemoRSS PID $($proc.Id) did not report Responding=True within 10s"
  }
  $errCount = Get-ErrorLogCount -ResolvedTargetDir $ResolvedTargetDir
  Write-Host "Started PriceMemoRSS PID $($proc.Id) Responding=True ErrorLogs=$errCount"
}

function Get-ErrorLogCount {
  param([string]$ResolvedTargetDir)
  $count = 0
  foreach ($d in @($ResolvedTargetDir, (Join-Path $ResolvedTargetDir 'cache'))) {
    if (Test-Path -LiteralPath $d) {
      $count += @(Get-ChildItem -LiteralPath $d -Filter '*-error.txt' -File -ErrorAction SilentlyContinue).Count
    }
  }
  return $count
}

function Backup-DesktopFiles {
  param(
    [string]$ResolvedTargetDir,
    [string]$Stamp
  )
  $bakDir = Join-Path $ResolvedTargetDir 'backups'
  $bakUiDir = Join-Path $bakDir 'ui'
  if (-not (Test-Path -LiteralPath $bakDir)) { New-Item -ItemType Directory -Path $bakDir -Force | Out-Null }
  if (-not (Test-Path -LiteralPath $bakUiDir)) { New-Item -ItemType Directory -Path $bakUiDir -Force | Out-Null }

  $exeDst = Join-Path $ResolvedTargetDir 'PriceMemoRSS.exe'
  $htmlDst = Join-Path $ResolvedTargetDir 'ui\live-rss.html'
  if (Test-Path -LiteralPath $exeDst) {
    $exeBak = Join-Path $bakDir "PriceMemoRSS.exe.$Stamp.bak"
    [IO.File]::Copy($exeDst, $exeBak, $true)
    Write-Host "Backed up EXE -> $exeBak"
  }
  if (Test-Path -LiteralPath $htmlDst) {
    $htmlBak = Join-Path $bakUiDir "live-rss.html.$Stamp.bak"
    [IO.File]::Copy($htmlDst, $htmlBak, $true)
    Write-Host "Backed up HTML -> $htmlBak"
  }
}

function Deploy-BuiltDirectory {
  param(
    [string]$SourceDistDir,
    [string]$ResolvedTargetDir,
    [string]$Stamp,
    [switch]$OnlyDryRun
  )
  $srcExe = Join-Path $SourceDistDir 'PriceMemoRSS.exe'
  $srcHtml = Join-Path $SourceDistDir 'ui\live-rss.html'
  if (-not (Test-Path -LiteralPath $srcExe)) { throw "Built EXE not found: $srcExe" }
  if (-not (Test-Path -LiteralPath $srcHtml)) { throw "Built HTML not found: $srcHtml" }

  $dstExe = Join-Path $ResolvedTargetDir 'PriceMemoRSS.exe'
  $dstHtml = Join-Path $ResolvedTargetDir 'ui\live-rss.html'
  $srcExeHash = Get-FileSha256OrMissing $srcExe
  $dstExeHash = Get-FileSha256OrMissing $dstExe
  $srcHtmlHash = Get-FileSha256OrMissing $srcHtml
  $dstHtmlHash = Get-FileSha256OrMissing $dstHtml

  Write-Host "EXE  src=$srcExeHash dst=$dstExeHash match=$($srcExeHash -eq $dstExeHash)"
  Write-Host "HTML src=$srcHtmlHash dst=$dstHtmlHash match=$($srcHtmlHash -eq $dstHtmlHash)"

  if ($OnlyDryRun) {
    Write-Host "DRY-RUN: TargetDir=$ResolvedTargetDir"
    Write-Host "DRY-RUN: Would backup EXE  -> $(Join-Path $ResolvedTargetDir "backups\PriceMemoRSS.exe.$Stamp.bak")"
    Write-Host "DRY-RUN: Would backup HTML -> $(Join-Path $ResolvedTargetDir "backups\ui\live-rss.html.$Stamp.bak")"
    Write-Host "DRY-RUN: No processes stopped and no target files modified."
    return
  }

  foreach ($dir in @($ResolvedTargetDir, (Join-Path $ResolvedTargetDir 'ui'), (Join-Path $ResolvedTargetDir 'backups\ui'))) {
    if (-not (Test-Path -LiteralPath $dir)) {
      New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
  }

  Backup-DesktopFiles -ResolvedTargetDir $ResolvedTargetDir -Stamp $Stamp
  Stop-PriceMemoProcess -ResolvedTargetDir $ResolvedTargetDir

  Copy-FileAtomic -Source $srcHtml -Destination $dstHtml
  Copy-FileAtomic -Source $srcExe -Destination $dstExe

  foreach ($dll in @('Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll')) {
    $srcDll = Join-Path $SourceDistDir $dll
    $dstDll = Join-Path $ResolvedTargetDir $dll
    if ((Test-Path -LiteralPath $srcDll) -and (-not (Test-Path -LiteralPath $dstDll))) {
      Copy-FileAtomic -Source $srcDll -Destination $dstDll
      Write-Host "Installed missing runtime DLL: $dll"
    }
  }

  $finalExeHash = Get-FileSha256OrMissing $dstExe
  $finalHtmlHash = Get-FileSha256OrMissing $dstHtml
  if ($finalExeHash -ne $srcExeHash) { throw "EXE SHA256 mismatch after deploy." }
  if ($finalHtmlHash -ne $srcHtmlHash) { throw "HTML SHA256 mismatch after deploy." }
  Write-Host "Deploy atomic copy verified (EXE and HTML SHA256 match)."

  Start-AndVerifyPriceMemo -ResolvedTargetDir $ResolvedTargetDir
}

function Get-ShortSha {
  return ((Invoke-Git rev-parse --short HEAD) | Select-Object -First 1).Trim()
}

function Get-VersionStamp {
  $ts = Get-Date -Format 'yyyyMMdd_HHmmss'
  $sha = Get-ShortSha
  return "${ts}_${sha}"
}

switch ($Action) {
  'status' {
    $branch = ((Invoke-Git rev-parse --abbrev-ref HEAD) | Select-Object -First 1).Trim()
    $head = Get-ShortSha
    $desc = ((Invoke-Git describe --tags --always) | Select-Object -First 1).Trim()
    $gitStatus = @(Invoke-Git status --short)

    Write-Host "=== Git Repository ==="
    Write-Host "Root=$repoRoot"
    Write-Host "Branch=$branch Head=$head Describe=$desc"
    if ($gitStatus.Count -eq 0) {
      Write-Host "WorkingTree=clean"
    } else {
      Write-Host "WorkingTree=dirty ($($gitStatus.Count) entries)"
      $gitStatus | ForEach-Object { Write-Host "  $_" }
    }

    Write-Host "=== Desktop Parity ($TargetDir) ==="
    $repoHtml = Join-Path $repoRoot 'ui\live-rss.html'
    $distExe = Join-Path $distDir 'PriceMemoRSS.exe'
    $dstHtml = Join-Path $TargetDir 'ui\live-rss.html'
    $dstExe = Join-Path $TargetDir 'PriceMemoRSS.exe'

    $hRepoHtml = Get-FileSha256OrMissing $repoHtml
    $hDstHtml = Get-FileSha256OrMissing $dstHtml
    Write-Host "HTML_PARITY=$($hRepoHtml -eq $hDstHtml) repo=$hRepoHtml desktop=$hDstHtml"

    $hDistExe = Get-FileSha256OrMissing $distExe
    $hDstExe = Get-FileSha256OrMissing $dstExe
    if ($hDistExe -eq 'MISSING') {
      Write-Host "EXE_PARITY=SKIP (no local dist build yet) desktop=$hDstExe"
    } else {
      Write-Host "EXE_PARITY=$($hDistExe -eq $hDstExe) dist=$hDistExe desktop=$hDstExe"
    }

    $procs = @(Get-Process -Name 'PriceMemoRSS' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
      Write-Host "Process=not running"
    } else {
      foreach ($p in $procs) {
        Write-Host "Process PID=$($p.Id) Responding=$($p.Responding)"
      }
    }

    $errCount = Get-ErrorLogCount -ResolvedTargetDir $TargetDir
    Write-Host "ErrorLogs=$errCount"

    $bakDir = Join-Path $TargetDir 'backups'
    if (Test-Path -LiteralPath $bakDir) {
      $baks = @(Get-ChildItem -LiteralPath $bakDir -Filter 'PriceMemoRSS.exe.*.bak' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
      Write-Host "ExeBackups=$($baks.Count)"
      $baks | Select-Object -First 3 | ForEach-Object {
        Write-Host "  $($_.Name) ($($_.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')))"
      }
    } else {
      Write-Host "ExeBackups=0"
    }
  }

  'save' {
    if ([string]::IsNullOrWhiteSpace($Message)) {
      throw "Parameter -Message is required for -Action save."
    }
    & $verifyScript
    Invoke-Git add -A | Out-Null
    & git -C $repoRoot diff --cached --quiet
    if ($LASTEXITCODE -eq 0) {
      Write-Host "Nothing to commit; working tree matches HEAD."
      break
    }
    if ($DryRun) {
      Write-Host "DRY-RUN: Staged changes summary:"
      Invoke-Git diff --cached --stat | ForEach-Object { Write-Host "  $_" }
      Invoke-Git reset | Out-Null
      Write-Host "DRY-RUN: Index reset; no commit created."
      break
    }
    Invoke-Git commit -m $Message | ForEach-Object { Write-Host $_ }
    if ($Push) {
      Invoke-Git push origin HEAD | ForEach-Object { Write-Host $_ }
    }
  }

  'deploy' {
    & $verifyScript
    $stamp = Get-VersionStamp
    Deploy-BuiltDirectory -SourceDistDir $distDir -ResolvedTargetDir $TargetDir -Stamp $stamp -OnlyDryRun:$DryRun
  }

  'rollback' {
    if (-not [string]::IsNullOrWhiteSpace($Ref)) {
      $resolvedCommit = ((Invoke-Git rev-parse --verify "$Ref^{commit}") | Select-Object -First 1).Trim()
      Write-Host "Rollback target ref=$Ref commit=$resolvedCommit"
      $tmpWt = Join-Path ([IO.Path]::GetTempPath()) ("pm_rollback_" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
      try {
        Invoke-Git worktree add --detach $tmpWt $resolvedCommit | ForEach-Object { Write-Host $_ }
        $wtBuild = Join-Path $tmpWt 'scripts\build.ps1'
        if (-not (Test-Path -LiteralPath $wtBuild)) {
          throw "Historical commit $Ref does not contain scripts\build.ps1"
        }
        & $wtBuild
        $wtDist = Join-Path $tmpWt 'dist\PriceMemoDesktop'
        $stamp = "pre_rollback_" + (Get-Date -Format 'yyyyMMdd_HHmmss') + "_" + (Get-ShortSha)
        Deploy-BuiltDirectory -SourceDistDir $wtDist -ResolvedTargetDir $TargetDir -Stamp $stamp -OnlyDryRun:$DryRun
      } finally {
        if (Test-Path -LiteralPath $tmpWt) {
          & git -C $repoRoot worktree remove --force $tmpWt 2>$null | Out-Null
          if (Test-Path -LiteralPath $tmpWt) {
            Remove-Item -LiteralPath $tmpWt -Recurse -Force -ErrorAction SilentlyContinue
          }
          & git -C $repoRoot worktree prune 2>$null | Out-Null
        }
      }
    } else {
      $bakDir = Join-Path $TargetDir 'backups'
      $bakUiDir = Join-Path $bakDir 'ui'
      if (-not (Test-Path -LiteralPath $bakDir)) {
        throw "Backup directory not found: $bakDir"
      }
      $latestExe = Get-ChildItem -LiteralPath $bakDir -Filter 'PriceMemoRSS.exe.*.bak' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
      if (-not $latestExe) {
        throw "No PriceMemoRSS.exe.*.bak snapshot found in $bakDir"
      }
      $stampPart = $latestExe.Name -replace '^PriceMemoRSS\.exe\.', '' -replace '\.bak$', ''
      $matchingHtml = Join-Path $bakUiDir "live-rss.html.$stampPart.bak"
      $latestHtml = if (Test-Path -LiteralPath $matchingHtml) {
        Get-Item -LiteralPath $matchingHtml
      } else {
        Get-ChildItem -LiteralPath $bakUiDir -Filter 'live-rss.html.*.bak' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
      }
      if (-not $latestHtml) {
        throw "No live-rss.html.*.bak snapshot found in $bakUiDir"
      }

      $exeBakHash = Get-FileSha256OrMissing $latestExe.FullName
      $htmlBakHash = Get-FileSha256OrMissing $latestHtml.FullName
      Write-Host "Snapshot EXE : $($latestExe.FullName) SHA256=$exeBakHash"
      Write-Host "Snapshot HTML: $($latestHtml.FullName) SHA256=$htmlBakHash"

      if ($DryRun) {
        Write-Host "DRY-RUN: Would restore both snapshots to $TargetDir and restart PriceMemoRSS."
        break
      }

      Stop-PriceMemoProcess -ResolvedTargetDir $TargetDir
      Copy-FileAtomic -Source $latestHtml.FullName -Destination (Join-Path $TargetDir 'ui\live-rss.html')
      Copy-FileAtomic -Source $latestExe.FullName -Destination (Join-Path $TargetDir 'PriceMemoRSS.exe')
      Start-AndVerifyPriceMemo -ResolvedTargetDir $TargetDir
    }
  }

  'release' {
    if ($Version -notmatch '^v\d+\.\d+(\.\d+)?$') {
      throw "Parameter -Version must match ^v\d+\.\d+(\.\d+)?$ (got: '$Version')."
    }
    $commitMsg = if ([string]::IsNullOrWhiteSpace($Message)) { "release: $Version" } else { $Message }
    & $verifyScript
    & $buildScript -Zip -Version $Version

    $dirty = @(Invoke-Git status --short)
    if ($DryRun) {
      Write-Host "DRY-RUN: Release $Version verified and zipped."
      if ($dirty.Count -gt 0) {
        Write-Host "DRY-RUN: Would commit $($dirty.Count) changed entries with message '$commitMsg'."
      }
      Write-Host "DRY-RUN: Would create annotated tag '$Version'."
      if ($DeployDesktop) {
        & $PSCommandPath -Action deploy -TargetDir $TargetDir -DryRun
      }
      if ($Push) {
        Write-Host "DRY-RUN: Would push HEAD and tag '$Version' to origin."
      }
      break
    }

    if ($dirty.Count -gt 0) {
      Invoke-Git add -A | Out-Null
      Invoke-Git commit -m $commitMsg | ForEach-Object { Write-Host $_ }
    }
    & git -C $repoRoot rev-parse -q --verify "refs/tags/$Version" *> $null
    if ($LASTEXITCODE -eq 0) {
      throw "Tag '$Version' already exists."
    }
    Invoke-Git tag -a $Version -m $commitMsg | Out-Null
    Write-Host "Created annotated tag: $Version"

    if ($DeployDesktop) {
      & $PSCommandPath -Action deploy -TargetDir $TargetDir
    }
    if ($Push) {
      Invoke-Git push origin HEAD | ForEach-Object { Write-Host $_ }
      Invoke-Git push origin $Version | ForEach-Object { Write-Host $_ }
    }
  }
}
