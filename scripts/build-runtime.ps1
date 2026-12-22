param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/ADPopusk.Runtime/ADPopusk.Runtime.csproj'

Write-Host "Building ADPopusk.Runtime ($Configuration)..."
dotnet build $project -c $Configuration -v q --nologo
if ($LASTEXITCODE -ne 0) {
    throw "ADPopusk.Runtime build failed."
}

$source = Join-Path $root "src/ADPopusk.Runtime/bin/$Configuration/netstandard2.0/ADPopusk.Runtime.dll"
$destination = Join-Path $root 'src/ADPopusk.Core/Resources/ADPopusk.Runtime.netstandard2.0.dll'
if (-not (Test-Path -LiteralPath $source)) {
    throw "Runtime output not found: $source"
}

Copy-Item -LiteralPath $source -Destination $destination -Force
Write-Host "Embedded runtime resource updated: $destination"
