param([switch]$Offline)

$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskProject = Join-Path $taskRoot 'src/NebulaLauncher.App/NebulaLauncher.App.csproj'
$taskProfile = Join-Path $taskRoot 'src/NebulaLauncher.App/Properties/PublishProfiles/Release-win-x64.pubxml'
$taskProperties = ([xml](Get-Content -LiteralPath $taskProfile -Raw -Encoding UTF8)).Project.PropertyGroup
. (Join-Path $PSScriptRoot 'release-runtime.ps1')
$taskVersion = [string]([xml](Get-Content -LiteralPath $taskProject -Raw -Encoding UTF8)).Project.PropertyGroup.Version
if ($taskVersion -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$') { throw 'Invalid application release version.' }
if ($taskProperties.Configuration -ne 'Release' -or $taskProperties.RuntimeIdentifier -ne 'win-x64' -or
    $taskProperties.SelfContained -ne 'false' -or $taskProperties.PublishSingleFile -ne 'false' -or
    $taskProperties.PublishTrimmed -ne 'false' -or $taskProperties.PublishAot -ne 'false' -or
    $taskProperties.RollForward -ne 'LatestPatch') {
    throw 'The release profile must describe an untrimmed, multi-file, framework-dependent Windows x64 Release.'
}
$taskRuntimeVersion = [string]$taskProperties.RuntimeFrameworkVersion
if ($taskRuntimeVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'An exact runtime patch version is required.' }
$taskPrerequisite = Read-RuntimePrerequisite (Join-Path $taskRoot 'packaging/windows/dotnet-runtime.json') $taskRuntimeVersion
$taskStamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$taskCandidate = Join-Path $taskRoot "outputs/releases/$taskVersion-win-x64/$taskStamp"
$taskPublish = Join-Path $taskCandidate 'application'
$taskArtifacts = Join-Path $taskRoot 'work/release-build'
$taskEnvironment = @{
    DOTNET_CLI_HOME = Join-Path $taskRoot 'work/dotnet-home'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = '1'
    DOTNET_CLI_USE_MSBUILD_SERVER = '0'
    NUGET_HTTP_CACHE_PATH = Join-Path $taskRoot 'work/nuget/http-cache'
    NUGET_SCRATCH = Join-Path $taskRoot 'work/nuget/scratch'
    APPDATA = Join-Path $taskRoot 'work/build-profile/roaming'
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

function Assert-X64Image {
    param([string]$Path)
    $taskStream = [IO.File]::OpenRead($Path)
    $taskReader = [IO.BinaryReader]::new($taskStream)
    try {
        if ($taskReader.ReadUInt16() -ne 0x5A4D) { throw "Missing DOS header: $Path" }
        $taskStream.Position = 0x3C
        $taskPeOffset = $taskReader.ReadInt32()
        if ($taskPeOffset -lt 0x40 -or $taskPeOffset -gt $taskStream.Length - 6) { throw "Invalid PE offset: $Path" }
        $taskStream.Position = $taskPeOffset
        if ($taskReader.ReadUInt32() -ne 0x00004550 -or $taskReader.ReadUInt16() -ne 0x8664) {
            throw "Expected an AMD64 PE image: $Path"
        }
    }
    finally { $taskReader.Dispose() }
}

Push-Location -LiteralPath $taskRoot
try {
    $taskWindowsPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    & $taskWindowsPowerShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-scripts.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'Script compatibility verification failed.' }
    New-Item -ItemType Directory -Force -Path $taskEnvironment.APPDATA | Out-Null
    $taskCommon = @('-m:1', '-nr:false', '-p:NebulaReleasePublish=true', "-p:ArtifactsPath=$taskArtifacts", '-p:UseSharedCompilation=false')
    # Applying the same properties to the whole graph keeps restore and publish consistent.
    foreach ($taskNode in $taskProperties.ChildNodes) {
        if ($taskNode.NodeType -eq [Xml.XmlNodeType]::Element) {
            $taskCommon += "-p:$($taskNode.Name)=$($taskNode.InnerText)"
        }
    }
    $taskRestore = @('restore', $taskProject, '--configfile', (Join-Path $taskRoot 'NuGet.Config'),
        '--locked-mode', '--disable-parallel') + $taskCommon
    if ($Offline) {
        $taskFeed = Join-Path $taskRoot 'work/nuget/feed'
        if (!(Test-Path -LiteralPath $taskFeed -PathType Container)) { throw 'Populate work/nuget/feed before using -Offline.' }
        $taskRestore += @('--source', $taskFeed)
    }
    Invoke-CheckedDotnet $taskRestore
    New-Item -ItemType Directory -Path $taskPublish | Out-Null
    Invoke-CheckedDotnet (@('publish', $taskProject, '--no-restore', '--output', $taskPublish) + $taskCommon)

    $taskConfig = Get-Content -LiteralPath (Join-Path $taskPublish 'NebulaLauncher.App.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $taskDependencies = Get-Content -LiteralPath (Join-Path $taskPublish 'NebulaLauncher.App.deps.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-FrameworkDependentConfiguration $taskConfig $taskDependencies $taskRuntimeVersion
    Assert-NoBundledRuntimeFiles @(Get-ChildItem -LiteralPath $taskPublish -File -Recurse | ForEach-Object { $_.FullName })
    foreach ($taskRequired in @('NebulaLauncher.App.exe', 'NebulaLauncher.App.dll', 'NebulaLauncher.App.deps.json',
        'NebulaLauncher.App.runtimeconfig.json', 'e_sqlite3.dll', 'LICENSE', 'THIRD_PARTY_NOTICES.md')) {
        if (!(Test-Path -LiteralPath (Join-Path $taskPublish $taskRequired) -PathType Leaf)) { throw "Missing published file: $taskRequired" }
    }
    foreach ($taskNative in @('NebulaLauncher.App.exe', 'e_sqlite3.dll')) {
        Assert-X64Image (Join-Path $taskPublish $taskNative)
    }
    # Keep the AppHost MIT attribution and supplemental framework notices unchanged.
    foreach ($taskLicense in Get-ChildItem -LiteralPath (Join-Path $taskRoot 'licenses') -File) {
        if ((Get-FileHash -LiteralPath $taskLicense.FullName -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $taskPublish "licenses/$($taskLicense.Name)") -Algorithm SHA256).Hash) {
            throw "Attribution was not copied unchanged: $($taskLicense.Name)"
        }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $taskRoot 'LICENSE') -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $taskPublish 'LICENSE') -Algorithm SHA256).Hash) {
        throw 'Project license was not copied unchanged.'
    }
    $taskFiles = @(Get-ChildItem -LiteralPath $taskPublish -File -Recurse | Sort-Object FullName)
    foreach ($taskFile in $taskFiles) {
        if ($taskFile.Name -match '(?i)(xunit|testhost|testplatform|NebulaLauncher\.(Tests|DesktopChecks)|^AGENTS(?:\.override)?\.md$|\.pdb$|\.db(?:-shm|-wal)?$|\.log$|\.ps1$|\.nupkg$)') {
            throw "Unexpected development or user-data file in candidate: $($taskFile.Name)"
        }
    }
    $taskRevision = $null
    $taskDirty = $null
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $taskGitOutput = & git rev-parse HEAD 2>$null
        if ($LASTEXITCODE -eq 0) {
            $taskRevision = [string]$taskGitOutput
            $taskGitStatus = @(& git status --porcelain 2>$null)
            if ($LASTEXITCODE -ne 0) { throw 'Unable to read source status.' }
            $taskDirty = $taskGitStatus.Count -gt 0
        }
    }
    $taskProductVersion = (Get-Item -LiteralPath (Join-Path $taskPublish 'NebulaLauncher.App.dll')).VersionInfo.ProductVersion
    if ($taskProductVersion.Split('+')[0] -ne $taskVersion) { throw 'Published application version differs from the source.' }
    if ($taskRevision -and $taskProductVersion -ne "$taskVersion+$taskRevision") { throw 'Published source revision differs from HEAD.' }
    $taskManifest = [ordered]@{
        SchemaVersion = 1
        Kind = 'local-release-candidate'
        Version = $taskVersion
        ProductVersion = $taskProductVersion
        SourceRevision = $taskRevision
        SourceDirty = $taskDirty
        SdkVersion = [string](& dotnet --version)
        RuntimeIdentifier = 'win-x64'
        RuntimeVersion = $taskRuntimeVersion
        SelfContained = $false
        DeploymentModel = 'framework-dependent'
        RollForward = 'LatestPatch'
        RuntimePrerequisite = $taskPrerequisite
        InstallerIncluded = $false
        CleanMachineValidated = $false
        CreatedUtc = [DateTime]::UtcNow.ToString('o')
        Files = @($taskFiles | ForEach-Object {
            [ordered]@{
                Path = $_.FullName.Substring($taskPublish.Length + 1).Replace('\', '/')
                Length = $_.Length
                Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            }
        })
    }
    $taskManifestPath = Join-Path $taskCandidate 'manifest.json'
    [IO.File]::WriteAllText($taskManifestPath, ($taskManifest | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
    Write-Output "Verified local candidate: $taskPublish"
    Write-Output "Version: $taskProductVersion; minimum shared Desktop Runtime: $taskRuntimeVersion; files: $($taskFiles.Count)"
    Write-Output "Manifest: $taskManifestPath"
    [pscustomobject]@{ CandidateDirectory = $taskCandidate; PublishDirectory = $taskPublish; ManifestPath = $taskManifestPath }
}
finally {
    Pop-Location
    foreach ($taskKey in $taskPreviousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($taskKey, $taskPreviousEnvironment[$taskKey], 'Process')
    }
}
