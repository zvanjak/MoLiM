# Builds MoLiM's setup: runs the tests, publishes the window with .NET inside (nothing else has to be installed),
# checks that no private file is in it, and compiles build\MoLiM.iss with Inno Setup 6.
# The version is <Version> in dotnet\Molim.Desktop\Molim.Desktop.csproj.
# Output: build\out\MoLiM-Setup-<version>.exe
param([switch]$SkipTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'dotnet\Molim.Desktop\Molim.Desktop.csproj'
$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> in $project" }
$out = Join-Path $PSScriptRoot 'out'
$publish = Join-Path $out 'publish'

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
  Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) is not installed.' }

# Beside the usual build output, which a MoLiM started with "dotnet run" keeps in use.
$artifacts = Join-Path $out 'artifacts'
if (-not $SkipTests) {
  dotnet test (Join-Path $root 'dotnet\Molim.slnx') --artifacts-path $artifacts --nologo -v q
  if ($LASTEXITCODE) { throw 'Tests failed: no setup was built.' }
}

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish --artifacts-path $artifacts --nologo -v q -p:DebugType=none "-p:PathMap=$root=MoLiM"
if ($LASTEXITCODE) { throw 'Publish failed.' }
& (Join-Path $PSScriptRoot 'check-files.ps1') $publish

& $iscc /Qp "/DAppVersion=$version" "/DPublishDir=$publish" (Join-Path $PSScriptRoot 'MoLiM.iss')
if ($LASTEXITCODE) { throw 'Inno Setup failed.' }
$setup = Join-Path $out "MoLiM-Setup-$version.exe"
"Built $setup ($([math]::Round((Get-Item $setup).Length / 1MB, 1)) MB)"
