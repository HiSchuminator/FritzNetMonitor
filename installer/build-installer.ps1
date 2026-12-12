# Baut die App und erzeugt installer\Output\FritzNetMonitor-Setup.exe (Windows IExpress) sowie ein ZIP als Rückfallebene.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $PSScriptRoot 'Output'
$stage = Join-Path $out 'stage'
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Push-Location $root
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o (Join-Path $out 'publish')
if ($LASTEXITCODE -ne 0) { throw 'Build fehlgeschlagen' }
Pop-Location

Copy-Item (Join-Path $out 'publish\FritzNetMonitor.exe') $stage
Copy-Item (Join-Path $PSScriptRoot 'Install.ps1') $stage
Copy-Item (Join-Path $PSScriptRoot 'Uninstall.ps1') $stage
Copy-Item (Join-Path $root 'app.ico') $stage

# version.json für die Update-Prüfung der App (Setup.exe + version.json zusammen in einen Ordner/auf eine Freigabe legen)
$ver = (Get-Item (Join-Path $out 'publish\FritzNetMonitor.exe')).VersionInfo.ProductVersion -replace '\+.*$', ''
(@{ version = $ver; setup = 'FritzNetMonitor-Setup.exe'; notes = '' } | ConvertTo-Json) | Set-Content -Path (Join-Path $out 'version.json') -Encoding UTF8

# Portable Version: EXE + portable.txt (Daten liegen dann im Ordner "Daten" daneben)
$pt = Join-Path $out 'portable'
if (Test-Path $pt) { Remove-Item $pt -Recurse -Force }
New-Item -ItemType Directory -Force $pt | Out-Null
Copy-Item (Join-Path $out 'publish\FritzNetMonitor.exe') $pt
"Portabler Modus: Diese Datei neben FritzNetMonitor.exe lassen. Einstellungen und Verlauf liegen dann im Ordner 'Daten' daneben." | Set-Content (Join-Path $pt 'portable.txt') -Encoding UTF8
Compress-Archive -Path (Join-Path $pt '*') -DestinationPath (Join-Path $out 'FritzNetMonitor-Portable.zip') -Force

# ZIP (Rückfallebene)
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath (Join-Path $out 'FritzNetMonitor-Setup.zip') -Force

# IExpress: selbstentpackendes Setup
$sed = Join-Path $out 'setup.sed'
$target = Join-Path $out 'FritzNetMonitor-Setup.exe'
@"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$target
FriendlyName=FritzNetMonitor Setup
AppLaunched=powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File Install.ps1
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
SourceFiles=SourceFiles
[Strings]
FILE0="FritzNetMonitor.exe"
FILE1="Install.ps1"
FILE2="Uninstall.ps1"
FILE3="app.ico"
[SourceFiles]
SourceFiles0=$stage\
[SourceFiles0]
%FILE0%=
%FILE1%=
%FILE2%=
%FILE3%=
"@ | Set-Content -Path $sed -Encoding ASCII

Start-Process "$env:WINDIR\System32\iexpress.exe" -ArgumentList '/N','/Q','setup.sed' -Wait -WorkingDirectory $out
if (Test-Path $target) { "Setup erstellt: $target  ({0:N1} MB)" -f ((Get-Item $target).Length / 1MB) }
else { "IExpress hat kein Setup erzeugt – Rückfallebene: " + (Join-Path $out 'FritzNetMonitor-Setup.zip') }
