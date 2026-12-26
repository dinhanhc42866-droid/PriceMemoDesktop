$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$uiHtml = Join-Path $repoRoot 'ui\live-rss.html'

Write-Host '=== 1. Regex Timeout Audit ==='
$csFiles = @(Get-ChildItem -LiteralPath $srcDir -Filter '*.cs' -File | Sort-Object Name)
$missingTimeouts = @()
foreach ($f in $csFiles) {
  $txt = [IO.File]::ReadAllText($f.FullName, [Text.Encoding]::UTF8)
  $rxMatches = [regex]::Matches($txt, 'new\s+(?:System\.Text\.RegularExpressions\.)?Regex\s*\(')
  foreach ($m in $rxMatches) {
    $start = $m.Index + $m.Length
    $depth = 1
    $i = $start
    $inStr = $false; $verbatim = $false; $inChar = $false
    while ($i -lt $txt.Length -and $depth -gt 0) {
      $c = $txt[$i]
      if ($inStr) {
        if ($verbatim) {
          if ($c -eq '"') {
            if ($i + 1 -lt $txt.Length -and $txt[$i + 1] -eq '"') { $i++ } else { $inStr = $false; $verbatim = $false }
          }
        } else {
          if ($c -eq '\') { $i++ } elseif ($c -eq '"') { $inStr = $false }
        }
      } elseif ($inChar) {
        if ($c -eq '\') { $i++ } elseif ($c -eq "'") { $inChar = $false }
      } else {
        if ($c -eq '@' -and $i + 1 -lt $txt.Length -and $txt[$i + 1] -eq '"') { $inStr = $true; $verbatim = $true; $i++ }
        elseif ($c -eq '"') { $inStr = $true }
        elseif ($c -eq "'") { $inChar = $true }
        elseif ($c -eq '(') { $depth++ }
        elseif ($c -eq ')') { $depth-- }
      }
      $i++
    }
    $argsStr = $txt.Substring($start, [Math]::Max(0, $i - $start - 1))
    if ($argsStr -notmatch 'TimeSpan|Timeout') {
      $line = ($txt.Substring(0, $m.Index) -split "`n").Count
      $missingTimeouts += "$($f.Name):$line"
    }
  }
}
if ($missingTimeouts.Count -gt 0) {
  throw "Regex constructors missing explicit timeout: $($missingTimeouts -join ', ')"
}
Write-Host "OK: $($csFiles.Count) C# files checked, 0 missing Regex timeouts."

Write-Host '=== 2. Secret & Local Path Audit ==='
$scriptFiles = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' -File | Where-Object { $_.Name -ne 'verify.ps1' } | ForEach-Object { $_.FullName })
$workflowDir = Join-Path $repoRoot '.github\workflows'
$workflowFiles = if (Test-Path -LiteralPath $workflowDir) { @(Get-ChildItem -LiteralPath $workflowDir -Filter '*.yml' -File | ForEach-Object { $_.FullName }) } else { @() }
$scanFiles = @($csFiles | ForEach-Object { $_.FullName }) + @($uiHtml) + $scriptFiles + $workflowFiles
$badPatterns = @(
  'C:\\Users\\[A-Za-z0-9._-]+\\',
  'sk-[A-Za-z0-9]{20,}',
  'ghp_[A-Za-z0-9]{20,}',
  'github_pat_[A-Za-z0-9_]{20,}',
  'AIza[0-9A-Za-z\-_]{25,}'
)
foreach ($pat in $badPatterns) {
  $hits = @(Select-String -Path $scanFiles -Pattern $pat -ErrorAction SilentlyContinue)
  if ($hits.Count -gt 0) {
    $sample = $hits | Select-Object -First 3 | ForEach-Object { "$($_.Filename):$($_.LineNumber)" }
    throw "Sensitive pattern matched ($pat): $($sample -join ', ')"
  }
}
Write-Host 'OK: 0 hardcoded local user paths or token patterns found.'

Write-Host '=== 3. UTF-8 No-BOM & JS Syntax Check ==='
$htmlBytes = [IO.File]::ReadAllBytes($uiHtml)
if ($htmlBytes.Length -ge 3 -and $htmlBytes[0] -eq 0xEF -and $htmlBytes[1] -eq 0xBB -and $htmlBytes[2] -eq 0xBF) {
  throw 'ui/live-rss.html must be UTF-8 without BOM.'
}
$nodeCmd = Get-Command node -ErrorAction SilentlyContinue
if ($nodeCmd) {
  $env:PM_CHECK_HTML = $uiHtml
  @'
const fs = require('fs');
const vm = require('vm');
const html = fs.readFileSync(process.env.PM_CHECK_HTML, 'utf8');
const re = /<script\b[^>]*>([\s\S]*?)<\/script>/gi;
let m, count = 0;
while ((m = re.exec(html)) !== null) {
  count++;
  new vm.Script(m[1], { filename: 'live-rss-block-' + count + '.js' });
}
if (count === 0) throw new Error('No script blocks found in live-rss.html');
console.log('OK: ' + count + ' script block(s) parsed cleanly.');
'@ | & $nodeCmd.Source
  if ($LASTEXITCODE -ne 0) {
    throw "Node vm.Script syntax validation failed with exit code $LASTEXITCODE"
  }
} else {
  Write-Host 'SKIP: node not installed; skipping vm.Script check.'
}

Write-Host '=== 4. Zero-Warning Compile Gate ==='
& (Join-Path $PSScriptRoot 'build.ps1')
Write-Host 'ALL VERIFICATION GATES PASSED.'
