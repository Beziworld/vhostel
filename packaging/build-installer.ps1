# Publishes a self-contained build and packs it into an installer in the dist directory.
#
# Requirements: .NET 10 SDK and Inno Setup 6 (https://jrsoftware.org/isinfo.php).

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content (Join-Path $root "Directory.Build.props"))).SelectSingleNode("//Version").InnerText
$app = Join-Path $root "dist\app"

if (Test-Path $app) { Remove-Item -Recurse -Force $app }
dotnet publish (Join-Path $root "src\Vhostel.App") -c Release -r win-x64 --self-contained true -o $app
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$compiler = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) { throw "Inno Setup 6 is not installed" }

& $compiler "/DVersion=$version" (Join-Path $PSScriptRoot "vhostel.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }

Get-ChildItem (Join-Path $root "dist") -Filter "Vhostel-$version-*.exe" | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
} | Set-Content (Join-Path $root "dist\SHA256SUMS.txt")
