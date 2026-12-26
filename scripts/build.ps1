param(
  [switch]$Zip,
  [string]$Version = 'v24.5.0'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$libDir = Join-Path $repoRoot 'lib'
$assetsDir = Join-Path $repoRoot 'assets'
$uiDir = Join-Path $repoRoot 'ui'
$distDir = Join-Path $repoRoot 'dist\PriceMemoDesktop'

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
  throw ".NET Framework 4.x x64 compiler not found at: $csc"
}

if (Test-Path -LiteralPath $distDir) {
  Remove-Item -LiteralPath $distDir -Recurse -Force
}
New-Item -ItemType Directory -Path (Join-Path $distDir 'ui') -Force | Out-Null

$csFiles = @(Get-ChildItem -LiteralPath $srcDir -Filter '*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
if ($csFiles.Count -eq 0) {
  throw "No C# source files found under $srcDir"
}

$exeOut = Join-Path $distDir 'PriceMemoRSS.exe'
Write-Host "Compiling $($csFiles.Count) C# 5 source files -> $exeOut"

& $csc /nologo /utf8output /platform:x64 /target:winexe /optimize+ /warn:4 /warnaserror+ `
  "/out:$exeOut" `
  "/win32icon:$(Join-Path $assetsDir 'Eclipse.ico')" `
  "/win32manifest:$(Join-Path $assetsDir 'window.manifest')" `
  "/lib:$libDir" `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Net.Http.dll `
  /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Xml.dll `
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
  /r:Microsoft.Web.WebView2.Core.dll /r:Microsoft.Web.WebView2.WinForms.dll `
  $csFiles

if ($LASTEXITCODE -ne 0) {
  throw "Compilation failed with exit code $LASTEXITCODE"
}

Copy-Item -LiteralPath (Join-Path $uiDir 'live-rss.html') -Destination (Join-Path $distDir 'ui\live-rss.html') -Force
Copy-Item -LiteralPath (Join-Path $assetsDir 'Eclipse.ico') -Destination (Join-Path $distDir 'Eclipse.ico') -Force
Copy-Item -LiteralPath (Join-Path $libDir 'Microsoft.Web.WebView2.Core.dll') -Destination (Join-Path $distDir 'Microsoft.Web.WebView2.Core.dll') -Force
Copy-Item -LiteralPath (Join-Path $libDir 'Microsoft.Web.WebView2.WinForms.dll') -Destination (Join-Path $distDir 'Microsoft.Web.WebView2.WinForms.dll') -Force
Copy-Item -LiteralPath (Join-Path $libDir 'WebView2Loader.dll') -Destination (Join-Path $distDir 'WebView2Loader.dll') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $distDir 'LICENSE') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $distDir 'THIRD_PARTY_NOTICES.md') -Force
Copy-Item -LiteralPath (Join-Path $libDir 'LICENSE.WebView2.txt') -Destination (Join-Path $distDir 'LICENSE.WebView2.txt') -Force
Copy-Item -LiteralPath (Join-Path $libDir 'NOTICE.WebView2.txt') -Destination (Join-Path $distDir 'NOTICE.WebView2.txt') -Force

Write-Host "Build succeeded: $exeOut ($((Get-Item -LiteralPath $exeOut).Length) bytes)"

if ($Zip) {
  Add-Type -AssemblyName System.IO.Compression
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zipPath = Join-Path $repoRoot "dist\PriceMemoDesktop-$Version-win-x64.zip"
  if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
  }
  [IO.Compression.ZipFile]::CreateFromDirectory($distDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
  $sha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
  Write-Host "Packaged: $zipPath ($((Get-Item -LiteralPath $zipPath).Length) bytes, SHA256=$sha)"
}
