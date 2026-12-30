# Tests the core, builds the plugin and packs it into dist\*.yak. Add -Install to put it into Rhino 8 (close Rhino first).
# -Platform mac packs the same plugin for Rhino for Mac, with a note that it is untested there.
param([ValidateSet('win', 'mac')][string]$Platform = 'win', [switch]$Install, [switch]$SkipTests)
$ErrorActionPreference = 'Stop'
if ($Install -and $Platform -ne 'win') { throw 'The Mac package installs on a Mac only.' }
Set-Location $PSScriptRoot
$yak = Join-Path $env:ProgramFiles 'Rhino 8\System\Yak.exe'
function Invoke-Step([scriptblock]$step) { & $step; if ($LASTEXITCODE) { throw "Failed: $step" } }

if (-not $SkipTests) { Invoke-Step { dotnet test tests/LandformBrush.Core.Tests -c Release --nologo } }
Invoke-Step { dotnet build src/LandformBrush.Rhino -c Release --nologo }

if (Test-Path dist) { Remove-Item dist -Recurse -Force }
New-Item -ItemType Directory dist/package/net7.0 | Out-Null
Copy-Item manifest.yml, icon/icon.png, LICENSE dist/package
foreach ($f in 'LandformBrush.rhp', 'LandformBrush.Core.dll', 'LandformBrush.runtimeconfig.json') {
    Copy-Item "src/LandformBrush.Rhino/bin/Release/net7.0/$f" dist/package/net7.0
}
if ($Platform -eq 'mac') {
    $note = '  MAC USERS: this is the Windows version with the Mac door unlocked, and nothing else changed. We have not tested it on a Mac and cannot promise that it works. Keyboard shortcuts are Windows only.'
    $text = [IO.File]::ReadAllText("$PWD/dist/package/manifest.yml") -replace "`r", ''
    [IO.File]::WriteAllText("$PWD/dist/package/manifest.yml", $text.Replace("`nurl:", "`n$note`nurl:"))
}
Push-Location dist/package
try { Invoke-Step { & $yak build --platform $Platform } } finally { Pop-Location }
Move-Item dist/package/*.yak dist
Remove-Item dist/package -Recurse -Force
$package = (Get-Item dist/*.yak).FullName
Write-Host "Built $package"

if ($Install) {
    if (Get-Process Rhino -ErrorAction SilentlyContinue) { throw 'Rhino is running. Close it, then install.' }
    Invoke-Step { & $yak install $package }
}
