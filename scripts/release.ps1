<#
.SYNOPSIS
  Builds Trainer Bridge for another Windows PC: one self-contained TrainerBridge.exe (no .NET needed there) in
  artifacts\TrainerBridge-<version>-win-x64.zip. Unzip it anywhere and run TrainerBridge.exe: on the first start the
  setup wizard opens (checks, trainer and Click, rider, MyWhoosh, shortcuts and start with Windows).

.EXAMPLE
  .\scripts\release.ps1             # build the zip
  .\scripts\release.ps1 -Publish    # build it and attach it to the GitHub release v<version> (gh, created when missing)
#>
[CmdletBinding()]
param([switch]$Publish)
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
[xml]$props = Get-Content (Join-Path $Root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
$out = Join-Path $Root 'artifacts\release'
$zip = Join-Path $Root "artifacts\TrainerBridge-$version-win-x64.zip"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

Write-Host "== Building $version (self-contained, single file)" -ForegroundColor Cyan
& dotnet publish (Join-Path $Root 'src\TrainerBridge\TrainerBridge.csproj') -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=embedded -o $out --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$exe = Join-Path $out 'TrainerBridge.exe'
$built = (& $exe --version | Out-String).Trim()
if ($built -notmatch [regex]::Escape($version)) { throw "The exe says '$built', expected $version" }

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $exe -DestinationPath $zip
'{0}: {1:N1} MB' -f $zip, ((Get-Item $zip).Length / 1MB)

if ($Publish) {
    Write-Host "== GitHub release v$version" -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    & gh release view "v$version" *> $null
    $exists = $LASTEXITCODE -eq 0
    $ErrorActionPreference = 'Stop'
    if ($exists) { & gh release upload "v$version" $zip --clobber }
    else {
        $notes = "Unzip and run TrainerBridge.exe (Windows 10/11 x64, no .NET needed): the setup wizard opens on the first start. " +
                 "Bonjour (Apple's Bonjour Print Services) is needed for MyWhoosh to find the bridge."
        & gh release create "v$version" $zip --title "Trainer Bridge $version" --notes $notes
    }
    if ($LASTEXITCODE -ne 0) { throw 'gh failed' }
}
