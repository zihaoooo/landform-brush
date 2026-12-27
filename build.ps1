# Tests the core, builds the plugin and packs it into dist\*.yak. Add -Install to put it into Rhino 8 (close Rhino first), and
# -Installer to make dist\*-Setup.exe for students, which needs Inno Setup 6.
param([switch]$Install, [switch]$Installer, [switch]$SkipTests)
$ErrorActionPreference = 'Stop'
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
Push-Location dist/package
try { Invoke-Step { & $yak build --platform win } } finally { Pop-Location }
Move-Item dist/package/*.yak dist
Remove-Item dist/package -Recurse -Force
$package = (Get-Item dist/*.yak).FullName
Write-Host "Built $package"

if ($Installer) {
    $iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
    $version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
    Invoke-Step { & $iscc /Qp "/DVersion=$version" "/DPackage=$package" installer\setup.iss }
    Write-Host "Built $((Get-Item dist/*-Setup.exe).FullName)"
}

if ($Install) {
    if (Get-Process Rhino -ErrorAction SilentlyContinue) { throw 'Rhino is running. Close it, then install.' }
    Invoke-Step { & $yak install $package }
}
