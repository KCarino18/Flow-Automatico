$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
New-Item -ItemType Directory -Force -Path "publish","updates\win-x64" | Out-Null

dotnet publish "src\FlowAutomatico.App\FlowAutomatico.App.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o "publish\app"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item "publish\app\FlowAutomatico.exe" "publish\Setup.exe" -Force
$hash = (Get-FileHash "publish\Setup.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Encoding ascii "publish\Setup.exe.sha256" $hash

if (Test-Path "publish\update.zip") { Remove-Item "publish\update.zip" }
Compress-Archive -Path "publish\app\FlowAutomatico.exe" -DestinationPath "publish\update.zip"
$zipHash = (Get-FileHash "publish\update.zip" -Algorithm SHA256).Hash.ToLowerInvariant()
Copy-Item "publish\update.zip" "publish\FlowAutomatico-1.0.1-win-x64.zip" -Force

$manifest = @"
{
  "product": "Flow Automatico",
  "version": "1.0.1",
  "platform": "win-x64",
  "channel": "stable",
  "url": "https://github.com/KCarino18/Flow-Automatico/releases/download/v1.0.1/FlowAutomatico-1.0.1-win-x64.zip",
  "sha256": "$zipHash",
  "notes": "Fixes startup, worker runs, folder triggers, undo, and path checks."
}
"@
$manifestPath = "updates\win-x64\manifest.json"
[System.IO.File]::WriteAllText((Join-Path $root $manifestPath), $manifest.Trim() + "`n")
dotnet run --project "src\FlowAutomatico.Keygen\FlowAutomatico.Keygen.csproj" -c Release -- sign ".secrets\update-signing.pem" $manifestPath "updates\win-x64\manifest.sig"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Output "Setup hash $hash"
Write-Output "Zip hash $zipHash"
