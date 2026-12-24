param(
    [Parameter(Mandatory = $true)][string]$RuntimeInstallerPath,
    [string]$CompilerPath = '',
    [string]$X64HostPath = ''
)

$ErrorActionPreference = 'Stop'
$taskRepoRoot = Split-Path -Parent $PSScriptRoot
$taskMetadata = Get-Content -LiteralPath (Join-Path $taskRepoRoot 'packaging\windows\dotnet-runtime.json') -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($CompilerPath)) {
    $CompilerPath = Join-Path $taskRepoRoot 'work\tools\inno-setup-7.1.0\ISCC.exe'
}
$taskCompiler = Get-Item -LiteralPath $CompilerPath
$taskSignature = Get-AuthenticodeSignature -LiteralPath $taskCompiler.FullName
if ($taskSignature.Status -ne 'Valid' -or $taskSignature.SignerCertificate.Subject -notmatch 'CN=Pyrsys B\.V\.') {
    throw 'The Inno Setup compiler must have a valid Pyrsys signature.'
}
$taskCompilerVersion = [string](& $taskCompiler.FullName --version)
if ($LASTEXITCODE -ne 0 -or $taskCompilerVersion.Trim() -cne '7.1.0') { throw 'Inno Setup 7.1.0 is required.' }

$taskPayload = Get-Item -LiteralPath $RuntimeInstallerPath
if ((Get-FileHash -LiteralPath $taskPayload.FullName -Algorithm SHA256).Hash -ne $taskMetadata.Installer.Sha256) {
    throw 'Supply the official runtime installer matching packaging/windows/dotnet-runtime.json. It will only be read, never executed.'
}
if ([string]::IsNullOrWhiteSpace($X64HostPath)) {
    $taskRegistry = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry32)
    try {
        $taskKey = $taskRegistry.OpenSubKey('SOFTWARE\dotnet\Setup\InstalledVersions\x64')
        try { if ($null -ne $taskKey) { $taskDotnetRoot = [string]$taskKey.GetValue('InstallLocation') } }
        finally { if ($null -ne $taskKey) { $taskKey.Dispose() } }
    }
    finally { $taskRegistry.Dispose() }
    if ([string]::IsNullOrWhiteSpace($taskDotnetRoot)) { $taskDotnetRoot = Join-Path $env:ProgramW6432 'dotnet' }
    $X64HostPath = Join-Path $taskDotnetRoot 'dotnet.exe'
}
$taskHost = Get-Item -LiteralPath $X64HostPath
$taskRunName = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$taskRunRoot = Join-Path $taskRepoRoot ('work\installer-runtime-checks\' + $taskRunName)
$taskDataRoot = Join-Path $taskRunRoot 'fixtures'
$null = New-Item -ItemType Directory -Path $taskDataRoot -Force
$taskArguments = @(
    '/Qp',
    "/DFixtureOutput=$taskRunRoot",
    "/DRuntimeVersion=$($taskMetadata.MinimumVersion)",
    "/DRuntimeInstallerUrl=$($taskMetadata.Installer.Url)",
    "/DRuntimeInstallerSha256=$($taskMetadata.Installer.Sha256)",
    "/DRuntimeInstallerFileName=$($taskMetadata.Installer.FileName)",
    (Join-Path $taskRepoRoot 'tests\InstallerChecks\RuntimePrerequisiteChecks.iss')
)
& $taskCompiler.FullName @taskArguments
if ($LASTEXITCODE -ne 0) { throw "Runtime fixture compilation failed: $LASTEXITCODE" }
$taskReport = Join-Path $taskRunRoot 'report.txt'
$taskRunArguments = @(
    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/LANG=english',
    ('/FixtureRoot="{0}"' -f $taskDataRoot),
    ('/Report="{0}"' -f $taskReport),
    ('/X64Host="{0}"' -f $taskHost.FullName),
    ('/RuntimePayload="{0}"' -f $taskPayload.FullName)
)
# InitializeSetup deliberately returns false after running the assertions:
# no installer wizard, install step, runtime process or UAC request follows.
$taskProcess = Start-Process -FilePath (Join-Path $taskRunRoot 'runtime-prerequisite-checks.exe') `
    -ArgumentList $taskRunArguments -WindowStyle Hidden -PassThru
if (-not $taskProcess.WaitForExit(60000)) {
    throw "The runtime fixture did not finish within 60 seconds. Inspect PID $($taskProcess.Id)."
}
$taskReportText = Get-Content -LiteralPath $taskReport -Raw
if ($taskProcess.ExitCode -ne 1 -or $taskReportText -match 'FAIL:' -or
    $taskReportText -notmatch 'PASS: \d+ assertions; no runtime executed, installed or removed\.') {
    throw "Runtime prerequisite checks failed. Report: $taskReport`r`n$taskReportText"
}
Write-Output $taskReportText.TrimEnd()
Write-Output "Report: $taskReport"

# Run the production migration policy only against freshly created fixture files.
& $taskCompiler.FullName /Qp "/DFixtureOutput=$taskRunRoot" (Join-Path $taskRepoRoot 'tests/InstallerChecks/LegacyRuntimeChecks.iss')
if ($LASTEXITCODE -ne 0) { throw 'Legacy migration fixture compilation failed.' }
$taskMigrationReport = Join-Path $taskRunRoot 'migration-report.txt'
$taskMigrationArguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART',
    ('/FixtureRoot="{0}"' -f (Join-Path $taskRunRoot 'migration-fixtures')), ('/Report="{0}"' -f $taskMigrationReport))
$taskMigrationProcess = Start-Process -FilePath (Join-Path $taskRunRoot 'legacy-runtime-checks.exe') `
    -ArgumentList $taskMigrationArguments -WindowStyle Hidden -PassThru
if (!$taskMigrationProcess.WaitForExit(60000)) { throw 'Migration fixture timed out.' }
$taskMigrationText = Get-Content -LiteralPath $taskMigrationReport -Raw
if ($taskMigrationProcess.ExitCode -ne 1 -or $taskMigrationText -match 'FAIL:' -or
    $taskMigrationText -notmatch 'PASS: \d+ migration assertions; isolated files only\.') {
    throw "Migration checks failed: $taskMigrationText"
}
Write-Output $taskMigrationText.TrimEnd()
Write-Output "Report: $taskMigrationReport"
