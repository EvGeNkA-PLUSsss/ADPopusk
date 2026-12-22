param(
    [switch]$SkipTests,
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sln = Join-Path $root 'ADPopusk.sln'
$tests = Join-Path $root 'tests/ADPopusk.Tests/ADPopusk.Tests.csproj'

& (Join-Path $PSScriptRoot 'build-runtime.ps1') -Configuration Release

Write-Host "Building solution (Release)..."
dotnet build $sln -c Release -v q --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Solution build failed."
}

if (-not $SkipTests) {
    Write-Host "Running tests (Release)..."
    dotnet test $tests -c Release -v q --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Tests failed."
    }
}

if (-not $SkipPublish) {
    $dist = Join-Path $root 'dist/win-x64'
    if (Test-Path -LiteralPath $dist) {
        $resolved = (Resolve-Path -LiteralPath $dist).Path
        if (-not $resolved.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean output outside the workspace: $resolved"
        }

        Remove-Item -LiteralPath $resolved -Recurse -Force
    }

    New-Item -ItemType Directory -Force -Path $dist | Out-Null

    $common = @(
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:IncludeAllContentForSelfExtract=true',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '-v', 'q',
        '--nologo'
    )

    Write-Host "Publishing GUI..."
    dotnet publish (Join-Path $root 'src/ADPopusk.Gui/ADPopusk.Gui.csproj') @common -o $dist
    if ($LASTEXITCODE -ne 0) {
        throw "GUI publish failed."
    }

    Write-Host "Publishing CLI..."
    dotnet publish (Join-Path $root 'src/ADPopusk.Cli/ADPopusk.Cli.csproj') @common -o $dist
    if ($LASTEXITCODE -ne 0) {
        throw "CLI publish failed."
    }

    $readme = Join-Path $root 'README.md'
    if (Test-Path -LiteralPath $readme) {
        Copy-Item -LiteralPath $readme -Destination (Join-Path $dist 'README.md') -Force
    }

    $docs = Join-Path $root 'docs'
    if (Test-Path -LiteralPath $docs) {
        Copy-Item -LiteralPath $docs -Destination (Join-Path $dist 'docs') -Recurse -Force
    }

    Write-Host "Publish complete:"
    Get-ChildItem -LiteralPath $dist | Select-Object Name, Length | Format-Table -AutoSize
}
