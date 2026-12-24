param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [switch]$Verify,
    [switch]$Offline
)

$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskEnvironment = @{
    DOTNET_CLI_HOME = Join-Path $taskRoot 'work/dotnet-home'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = '1'
    DOTNET_CLI_USE_MSBUILD_SERVER = '0'
    NUGET_HTTP_CACHE_PATH = Join-Path $taskRoot 'work/nuget/http-cache'
    NUGET_SCRATCH = Join-Path $taskRoot 'work/nuget/scratch'
    APPDATA = Join-Path $taskRoot 'work/build-profile/roaming'
    NEBULA_TEST_ROOT = Join-Path $taskRoot 'work/test-data'
}
$taskPreviousEnvironment = @{}
foreach ($taskKey in $taskEnvironment.Keys) {
    $taskPreviousEnvironment[$taskKey] = [Environment]::GetEnvironmentVariable($taskKey, 'Process')
    [Environment]::SetEnvironmentVariable($taskKey, $taskEnvironment[$taskKey], 'Process')
}

function Invoke-CheckedDotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet command failed with exit code $LASTEXITCODE" }
}

Push-Location -LiteralPath $taskRoot
try {
    if ($Verify) {
        $taskWindowsPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
        if (!(Test-Path -LiteralPath $taskWindowsPowerShell -PathType Leaf)) { throw 'Windows PowerShell is required for script compatibility verification.' }
        & $taskWindowsPowerShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-scripts.ps1')
        if ($LASTEXITCODE -ne 0) { throw 'PowerShell script encoding or syntax verification failed.' }
    }
    New-Item -ItemType Directory -Force -Path $taskEnvironment.APPDATA | Out-Null
    $taskRestore = @('restore', 'NebulaLauncher.slnx', '--configfile', 'NuGet.Config', '--locked-mode', '--disable-parallel', '-m:1', '-nr:false')
    if ($Offline) {
        $taskFeed = Join-Path $taskRoot 'work/nuget/feed'
        if (!(Test-Path -LiteralPath $taskFeed)) { throw 'Offline package feed is missing. Run an online restore first or populate work/nuget/feed.' }
        $taskRestore += @('--source', $taskFeed)
    }
    Invoke-CheckedDotnet $taskRestore
    Invoke-CheckedDotnet @('build', 'NebulaLauncher.slnx', '-c', $Configuration, '--no-restore', '-m:1', '-nr:false', '-p:UseSharedCompilation=false')
    if ($Verify) {
        Invoke-CheckedDotnet @('test', 'tests/NebulaLauncher.Tests/NebulaLauncher.Tests.csproj', '-c', $Configuration,
            '--no-build', '--no-restore', '-m:1', '-nr:false', '--logger', 'trx;LogFileName=tests.trx', '--results-directory', 'work/test-results')
        # The apphost applies the Windows compatibility and DPI manifest required by child layered surfaces.
        $taskDesktopChecks = Join-Path $taskRoot "tests/NebulaLauncher.DesktopChecks/bin/$Configuration/net10.0-windows/NebulaLauncher.DesktopChecks.exe"
        & $taskDesktopChecks 'work/desktop-checks'
        if ($LASTEXITCODE -ne 0) { throw "Desktop checks failed with exit code $LASTEXITCODE" }
    }
}
finally {
    Pop-Location
    foreach ($taskKey in $taskPreviousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($taskKey, $taskPreviousEnvironment[$taskKey], 'Process')
    }
}
