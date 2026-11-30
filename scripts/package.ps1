[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $project = 'src\RoboRelay\RoboRelay.csproj'
    $version = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version
    dotnet publish $project -c Release -r win-x64 -p:PublishAot=true -o artifacts\publish
    if ($LASTEXITCODE) { throw 'NativeAOT publish failed' }
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    if (!$iscc) { $iscc = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe' }
    & $iscc /Qp "/DAppVersion=$version" 'packaging\RoboRelay.iss'
    if ($LASTEXITCODE) { throw 'Inno Setup compilation failed' }
    $name = "RoboRelay-$version-win-x64-setup.exe"
    $hash = (Get-FileHash "artifacts\release\$name" -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText((Join-Path $repo 'artifacts\release\SHA256SUMS.txt'), "$hash  $name" + [Environment]::NewLine)
    Write-Output "$name  $hash"
}
finally { Pop-Location }
