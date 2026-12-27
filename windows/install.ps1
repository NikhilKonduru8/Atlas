# Installs a built Atlas for the current user: %LOCALAPPDATA%\Programs\Atlas\Atlas.exe plus Start menu
# and Desktop shortcuts, then starts it. Run build.ps1 first. Quits and replaces a running copy.
# Run it from a normal PowerShell window: some apps' built-in shells redirect %LOCALAPPDATA%.
param(
  [string]$Source = (Join-Path $PSScriptRoot "dist\Atlas.exe"),
  [string]$Folder = (Join-Path $env:LOCALAPPDATA "Programs\Atlas"),
  [switch]$CopyOnly   # just copy the exe: no shortcuts, don't start it
)
$ErrorActionPreference = "Stop"
if (-not (Test-Path $Source)) { throw "$Source not found. Run build.ps1 first." }
$exe = Join-Path $Folder "Atlas.exe"

$running = @(Get-Process Atlas -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
if ($running) {
  $running | Stop-Process -Force
  $running | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue
}
New-Item -ItemType Directory -Force $Folder | Out-Null
# Antivirus can keep the old file locked for a while after Atlas quits: retry.
for ($i = 1; ; $i++) {
  try { Copy-Item $Source $exe -Force; break }
  catch { if ($i -ge 30) { throw }; Start-Sleep -Seconds 1 }
}
Write-Host "Installed $exe"
if ($CopyOnly) { return }

$shell = New-Object -ComObject WScript.Shell
foreach ($path in @(
  (Join-Path ([Environment]::GetFolderPath("Programs")) "Atlas.lnk"),
  (Join-Path ([Environment]::GetFolderPath("Desktop")) "Atlas.lnk")
)) {
  $link = $shell.CreateShortcut($path)
  $link.TargetPath = $exe
  $link.WorkingDirectory = $Folder
  $link.IconLocation = "$exe,0"
  $link.Description = "Atlas: dictation and Claude on your screen"
  $link.Save()
  Write-Host "Shortcut: $path"
}
Start-Process $exe
Write-Host "Atlas started. The first launch downloads the speech model (about 660 MB)."
