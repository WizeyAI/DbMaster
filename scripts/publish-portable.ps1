# Builds the portable Windows release: artifacts\DbMaster-win-x64\DbMaster.exe (+ zip).
param([string]$Runtime = "win-x64", [string]$Configuration = "Release")
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "artifacts\DbMaster-$Runtime"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
dotnet publish "$root\src\DbMaster.App\DbMaster.App.csproj" -c $Configuration -r $Runtime --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -p:PublishReadyToRun=false -o $out
New-Item -ItemType File -Path (Join-Path $out "DbMaster.Data\.portable") -Force | Out-Null
$zip = "$out.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "$out\*" -DestinationPath $zip
Write-Host "Portable build: $out"
Write-Host "Zip: $zip"
