# Baut den NAS-Dienst als einzelne Linux-Datei (ohne .NET-Installation auf dem NAS) und packt Anleitung und Startdateien dazu.
# Ergebnis: service\Output\fritznetmonitor-nas.zip
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $here 'Output'; $stage = Join-Path $out 'stage'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($rid in 'linux-x64', 'linux-arm64') {
  dotnet publish "$here\FritzNetMonitor.Service\FritzNetMonitor.Service.csproj" -c Release -r $rid --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$out\$rid" | Out-Null
  New-Item -ItemType Directory -Force "$stage\$rid" | Out-Null
  Copy-Item "$out\$rid\fritznetmonitor-service" "$stage\$rid\fritznetmonitor-service"
}
Copy-Item "$here\nas\*" $stage -Recurse
New-Item -ItemType Directory -Force "$stage\docker\app" | Out-Null
Copy-Item "$out\linux-x64\fritznetmonitor-service" "$stage\docker\app\fritznetmonitor-service"   # Docker-Variante: x64 (Intel/AMD) liegt schon bereit
Copy-Item "$here\FritzNetMonitor.Service\config.example.json" $stage
Compress-Archive -Path "$stage\*" -DestinationPath "$out\fritznetmonitor-nas.zip" -Force
Write-Host "Fertig: $out\fritznetmonitor-nas.zip"
