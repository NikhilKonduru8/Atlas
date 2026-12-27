# Builds the single-file Windows apps and runs their built-in checks:
#   windows\dist\Atlas.exe  and  windows\dist-dictate\AtlasDictate.exe
# Needs the .NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0).
param([switch]$SkipChecks)
$ErrorActionPreference = "Stop"

# A per-user SDK (%LOCALAPPDATA%\Microsoft\dotnet) works without admin rights and isn't on PATH.
$dotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
  $command = Get-Command dotnet -ErrorAction SilentlyContinue
  if (-not $command) { throw "The .NET 10 SDK isn't installed. Get it from https://dotnet.microsoft.com/download/dotnet/10.0" }
  $dotnet = $command.Source
}
if (-not (& $dotnet --list-sdks | Where-Object { $_ -like "10.*" })) {
  throw "The .NET 10 SDK isn't installed. Get it from https://dotnet.microsoft.com/download/dotnet/10.0"
}

foreach ($app in @(
  @{ Project = "Atlas\Atlas.csproj"; Out = "dist"; Exe = "Atlas.exe" },
  @{ Project = "AtlasDictate\AtlasDictate.csproj"; Out = "dist-dictate"; Exe = "AtlasDictate.exe" }
)) {
  $out = Join-Path $PSScriptRoot $app.Out
  & $dotnet publish (Join-Path $PSScriptRoot $app.Project) -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $out
  if ($LASTEXITCODE -ne 0) { throw "Building $($app.Exe) failed." }
  $exe = Join-Path $out $app.Exe
  if (-not $SkipChecks) {
    & $exe --selftest | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$($app.Exe) --selftest failed." }
  }
  Write-Host "Built $exe"
}
