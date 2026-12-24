param(
    [switch]$Offline,
    [string]$CompilerPath
)

$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskAppProject = Join-Path $taskRoot 'src/NebulaLauncher.App/NebulaLauncher.App.csproj'
$taskHelperProject = Join-Path $taskRoot 'src/NebulaLauncher.Maintenance/NebulaLauncher.Maintenance.csproj'
$taskProfile = Join-Path $taskRoot 'src/NebulaLauncher.App/Properties/PublishProfiles/Release-win-x64.pubxml'
$taskInstallerScript = Join-Path $taskRoot 'packaging/windows/NebulaLauncher.iss'
. (Join-Path $PSScriptRoot 'release-runtime.ps1')
$taskProductId = '66D5BDF7-A82D-4682-B84D-667EBB6C5421'
$taskCompilerVersion = '7.1.0'
$taskVersion = [string]([xml](Get-Content -LiteralPath $taskAppProject -Raw -Encoding UTF8)).Project.PropertyGroup.Version
$taskHelperVersion = [string]([xml](Get-Content -LiteralPath $taskHelperProject -Raw -Encoding UTF8)).Project.PropertyGroup.Version
$taskProperties = ([xml](Get-Content -LiteralPath $taskProfile -Raw -Encoding UTF8)).Project.PropertyGroup
$taskRuntimeVersion = [string]$taskProperties.RuntimeFrameworkVersion
if ($taskVersion -cne $taskHelperVersion) { throw 'Application and maintenance versions must match.' }
# Beta builds occupy the fourth numeric version component. Stable/RC mapping needs an explicit future policy.
if ($taskVersion -notmatch '^(\d+)\.(\d+)\.(\d+)-beta\.([1-9]\d*)$') { throw 'The installer currently supports numbered beta releases only.' }
$taskParts = @($Matches[1], $Matches[2], $Matches[3], $Matches[4])
foreach ($taskPart in $taskParts) {
    $taskNumber = 0
    if (![int]::TryParse($taskPart, [ref]$taskNumber) -or $taskNumber -lt 0 -or $taskNumber -gt 65535) {
        throw 'Installer numeric version components must fit unsigned 16-bit values.'
    }
}
$taskNumericVersion = $taskParts -join '.'
if ($taskProperties.Configuration -ne 'Release' -or $taskProperties.RuntimeIdentifier -ne 'win-x64' -or
    $taskProperties.SelfContained -ne 'false' -or $taskProperties.PublishSingleFile -ne 'false' -or
    $taskProperties.PublishTrimmed -ne 'false' -or $taskProperties.PublishAot -ne 'false' -or
    $taskProperties.RollForward -ne 'LatestPatch' -or
    $taskRuntimeVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw 'A pinned, untrimmed framework-dependent win-x64 application release profile is required.'
}
$taskPrerequisite = Read-RuntimePrerequisite (Join-Path $taskRoot 'packaging/windows/dotnet-runtime.json') $taskRuntimeVersion
if (!$CompilerPath) { $CompilerPath = Join-Path $taskRoot 'work/tools/inno-setup-7.1.0/ISCC.exe' }
$CompilerPath = [IO.Path]::GetFullPath($CompilerPath)

function Assert-NoReparsePoint {
    param([string]$Path)
    $taskCurrentPath = [IO.Path]::GetFullPath($Path)
    while ($taskCurrentPath) {
        $taskEntry = Get-Item -LiteralPath $taskCurrentPath -Force -ErrorAction Stop
        if (($taskEntry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse path is not allowed: $taskCurrentPath" }
        $taskParentPath = [IO.Path]::GetDirectoryName($taskCurrentPath)
        if (!$taskParentPath -or $taskParentPath -eq $taskCurrentPath) { break }
        $taskCurrentPath = $taskParentPath
    }
}

function Assert-PeImage {
    param([string]$Path, [uint16[]]$AllowedMachines = @(0x8664))
    $taskStream = [IO.File]::OpenRead($Path)
    $taskReader = [IO.BinaryReader]::new($taskStream)
    try {
        if ($taskReader.ReadUInt16() -ne 0x5A4D) { throw "Missing DOS header: $Path" }
        $taskStream.Position = 0x3C
        $taskPeOffset = $taskReader.ReadInt32()
        if ($taskPeOffset -lt 0x40 -or $taskPeOffset -gt $taskStream.Length - 6) { throw "Invalid PE offset: $Path" }
        $taskStream.Position = $taskPeOffset
        if ($taskReader.ReadUInt32() -ne 0x00004550) { throw "Missing PE signature: $Path" }
        $taskMachine = $taskReader.ReadUInt16()
        if ($AllowedMachines -notcontains $taskMachine) { throw "Unexpected PE machine type: $Path" }
        return $taskMachine
    }
    finally { $taskReader.Dispose() }
}

function Get-Sha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Assert-ApplicationManifest {
    param([string]$Directory, [string]$ManifestPath)
    Assert-NoReparsePoint $Directory
    Assert-NoReparsePoint $ManifestPath
    $taskManifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($taskManifest.SchemaVersion -ne 1 -or $taskManifest.Kind -cne 'local-release-candidate' -or
        $taskManifest.Version -cne $taskVersion -or $taskManifest.RuntimeIdentifier -cne 'win-x64' -or
        $taskManifest.RuntimeVersion -cne $taskRuntimeVersion -or $taskManifest.SelfContained -ne $false -or
        $taskManifest.DeploymentModel -cne 'framework-dependent' -or $taskManifest.RollForward -cne 'LatestPatch') {
        throw 'Application manifest does not describe this exact release configuration.'
    }
    $taskManifestPrerequisite = $taskManifest.RuntimePrerequisite | ConvertTo-Json -Depth 8 -Compress
    if ($taskManifestPrerequisite -cne ($taskPrerequisite | ConvertTo-Json -Depth 8 -Compress)) { throw 'Application runtime prerequisite metadata differs from this build.' }
    Assert-FrameworkDependentConfiguration (Get-Content -LiteralPath (Join-Path $Directory 'NebulaLauncher.App.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json) (Get-Content -LiteralPath (Join-Path $Directory 'NebulaLauncher.App.deps.json') -Raw -Encoding UTF8 | ConvertFrom-Json) $taskRuntimeVersion
    Assert-NoBundledRuntimeFiles @(Get-ChildItem -LiteralPath $Directory -File -Recurse | ForEach-Object { $_.FullName })
    $taskSeen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $taskManifestFiles = @($taskManifest.Files)
    if ($taskManifestFiles.Count -eq 0) { throw 'Application manifest has no files.' }
    $taskDirectoryPrefix = [IO.Path]::GetFullPath($Directory).TrimEnd('\') + '\'
    foreach ($taskFile in $taskManifestFiles) {
        $taskRelative = [string]$taskFile.Path
        if (!$taskRelative -or $taskRelative.Contains('\') -or $taskRelative.Contains(':') -or
            $taskRelative.StartsWith('/') -or $taskRelative.EndsWith('/') -or
            @($taskRelative.Split('/') | Where-Object { $_ -eq '' -or $_ -eq '.' -or $_ -eq '..' -or $_.TrimEnd(' ', '.') -cne $_ }).Count -gt 0 -or
            !$taskSeen.Add($taskRelative) -or [string]$taskFile.Sha256 -notmatch '^[0-9a-fA-F]{64}$') {
            throw "Invalid or duplicated application manifest path: $taskRelative"
        }
        $taskFullPath = [IO.Path]::GetFullPath((Join-Path $Directory $taskRelative.Replace('/', '\')))
        if (!$taskFullPath.StartsWith($taskDirectoryPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Application manifest path escaped its directory.' }
        Assert-NoReparsePoint $taskFullPath
        $taskActualFile = Get-Item -LiteralPath $taskFullPath -Force
        if ($taskActualFile.PSIsContainer -or $taskActualFile.Length -ne $taskFile.Length -or
            (Get-Sha256 $taskFullPath) -cne ([string]$taskFile.Sha256).ToLowerInvariant()) {
            throw "Application candidate differs from its manifest: $taskRelative"
        }
    }
    $taskActualEntries = @(Get-ChildItem -LiteralPath $Directory -Recurse -Force)
    foreach ($taskEntry in $taskActualEntries) {
        if (($taskEntry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Application candidate contains a reparse point.' }
        if (!$taskEntry.PSIsContainer) {
            $taskRelative = $taskEntry.FullName.Substring($taskDirectoryPrefix.Length).Replace('\', '/')
            if (!$taskSeen.Contains($taskRelative)) { throw "Unlisted application candidate file: $taskRelative" }
        }
    }
    if (@($taskActualEntries | Where-Object { !$_.PSIsContainer }).Count -ne $taskManifestFiles.Count) {
        throw 'Application candidate file count differs from its manifest.'
    }
    return $taskManifest
}

function Invoke-CheckedDotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { throw "dotnet command failed with exit code $LASTEXITCODE" }
}

Assert-NoReparsePoint $CompilerPath
$taskSignature = Get-AuthenticodeSignature -LiteralPath $CompilerPath
if ($taskSignature.Status -ne 'Valid' -or !$taskSignature.SignerCertificate -or
    $taskSignature.SignerCertificate.Subject -notmatch '(?:^|,\s*)CN=Pyrsys B\.V\.(?:,|$)') {
    throw 'Use the verified official Inno Setup compiler signed by Pyrsys B.V.'
}
$taskDetectedCompilerVersion = [string](& $CompilerPath --version)
if ($LASTEXITCODE -ne 0 -or $taskDetectedCompilerVersion.Trim() -cne $taskCompilerVersion) { throw "Inno Setup $taskCompilerVersion is required." }
$taskCompilerHash = Get-Sha256 $CompilerPath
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
Push-Location -LiteralPath $taskRoot
try {
    $taskPublishResults = @()
    & (Join-Path $PSScriptRoot 'publish-release.ps1') -Offline:$Offline | ForEach-Object {
        if ($_ -isnot [string] -and $_.CandidateDirectory -and $_.PublishDirectory -and $_.ManifestPath) {
            $taskPublishResults += $_
        } else { Write-Host $_ }
    }
    if ($taskPublishResults.Count -ne 1) { throw 'Release publishing did not return one structured candidate result.' }
    $taskPublishResult = $taskPublishResults[0]
    $taskCandidate = [IO.Path]::GetFullPath($taskPublishResult.CandidateDirectory)
    $taskApplication = [IO.Path]::GetFullPath($taskPublishResult.PublishDirectory)
    $taskManifestPath = [IO.Path]::GetFullPath($taskPublishResult.ManifestPath)
    $taskExpectedPrefix = [IO.Path]::GetFullPath((Join-Path $taskRoot 'outputs/releases')).TrimEnd('\') + '\'
    if (!$taskCandidate.StartsWith($taskExpectedPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        $taskApplication -cne (Join-Path $taskCandidate 'application') -or $taskManifestPath -cne (Join-Path $taskCandidate 'manifest.json')) {
        throw 'Publishing returned unexpected candidate locations.'
    }
    $taskAppManifest = Assert-ApplicationManifest $taskApplication $taskManifestPath
    $taskMaintenance = Join-Path $taskCandidate 'maintenance'
    $taskInstallerOutput = Join-Path $taskCandidate 'installer'
    if ((Test-Path -LiteralPath $taskMaintenance) -or (Test-Path -LiteralPath $taskInstallerOutput)) { throw 'Installer output must be new and isolated.' }
    New-Item -ItemType Directory -Path $taskMaintenance, $taskInstallerOutput | Out-Null
    $taskArtifacts = Join-Path $taskRoot 'work/maintenance-build'
    New-Item -ItemType Directory -Force -Path $taskArtifacts | Out-Null
    Assert-NoReparsePoint $taskArtifacts
    $taskCommon = @('-m:1', '-nr:false', '-p:NebulaMaintenancePublish=true', "-p:ArtifactsPath=$taskArtifacts", '-p:UseSharedCompilation=false')
    foreach ($taskNode in $taskProperties.ChildNodes) {
        if ($taskNode.NodeType -eq [Xml.XmlNodeType]::Element -and $taskNode.Name -ne 'PublishSingleFile') {
            $taskCommon += "-p:$($taskNode.Name)=$($taskNode.InnerText)"
        }
    }
    $taskCommon += @('-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=false')
    $taskRestore = @('restore', $taskHelperProject, '--configfile', (Join-Path $taskRoot 'NuGet.Config'), '--locked-mode', '--disable-parallel') + $taskCommon
    if ($Offline) {
        $taskFeed = Join-Path $taskRoot 'work/nuget/feed'
        if (!(Test-Path -LiteralPath $taskFeed -PathType Container)) { throw 'Populate work/nuget/feed before using -Offline.' }
        $taskRestore += @('--source', $taskFeed)
    }
    Invoke-CheckedDotnet $taskRestore
    Invoke-CheckedDotnet (@('publish', $taskHelperProject, '--no-restore', '--output', $taskMaintenance) + $taskCommon)
    $taskHelper = Join-Path $taskMaintenance 'NebulaLauncher.Maintenance.exe'
    Assert-NoReparsePoint $taskHelper
    $null = Assert-PeImage $taskHelper
    if ((Get-Item -LiteralPath $taskHelper).VersionInfo.ProductVersion -cne $taskAppManifest.ProductVersion) {
        throw 'Maintenance executable version/revision differs from the application candidate.'
    }
    $taskSidecars = @(Get-ChildItem -LiteralPath $taskMaintenance -Recurse -File | Where-Object { $_.Name -match '(?i)(\.dll$|\.pdb$|\.deps\.json$|\.runtimeconfig\.json$)' })
    if ($taskSidecars.Count -gt 0) { throw 'Maintenance output still depends on external DLLs or runtime files.' }
    $taskBundle = Assert-FrameworkDependentBundle $taskHelper $taskRuntimeVersion
    # Recheck after helper publishing: the compiler receives only the manifest-verified app and one helper executable.
    $null = Assert-ApplicationManifest $taskApplication $taskManifestPath
    $taskRuntimeVerification = Get-VerifiedRuntimeInstaller $taskPrerequisite (Join-Path $taskRoot 'work/tools/dotnet-runtime') -Offline:$Offline
    $taskLegacyCount = 0
    $taskLegacyPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($taskLine in (Get-Content -LiteralPath (Join-Path $taskRoot 'packaging/windows/LegacyRuntimeFiles.iss') -Encoding UTF8)) {
        if ($taskLine -match "^\s*Entries\.Add\('([^'|]+)\|([a-f0-9|]+)'\);$") {
            $taskRelative = $Matches[1]
            $taskHashes = $Matches[2].Split('|')
            if ($taskRelative.Contains('..') -or $taskRelative.Contains(':') -or $taskRelative.StartsWith('\') -or
                !$taskLegacyPaths.Add($taskRelative) -or @($taskHashes | Where-Object { $_ -cnotmatch '^[a-f0-9]{64}$' }).Count -gt 0 -or
                (Test-Path -LiteralPath (Join-Path $taskApplication $taskRelative))) { throw "Legacy runtime cleanup overlaps or has invalid data: $taskRelative" }
            $taskLegacyCount++
        }
    }
    if ($taskLegacyCount -lt 400) { throw 'Legacy runtime cleanup manifest is incomplete.' }
    $taskCompilerArguments = @('--quiet', '--no-ide-signtools', '--no-signing', "--define=AppSource=$taskApplication",
        "--define=MaintenanceSource=$taskHelper", "--define=InstallerOutput=$taskInstallerOutput",
        "--define=AppVersion=$taskVersion", "--define=NumericVersion=$taskNumericVersion",
        "--define=AppRuntimeConfigSha256=$((Get-FileHash -LiteralPath (Join-Path $taskApplication 'NebulaLauncher.App.runtimeconfig.json') -Algorithm SHA256).Hash.ToLowerInvariant())",
        "--define=RuntimeVersion=$taskRuntimeVersion", "--define=RuntimeInstallerUrl=$($taskPrerequisite.Installer.Url)",
        "--define=RuntimeInstallerSha256=$($taskPrerequisite.Installer.Sha256)",
        "--define=RuntimeInstallerFileName=$($taskPrerequisite.Installer.FileName)", $taskInstallerScript)
    & $CompilerPath @taskCompilerArguments | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed with exit code $LASTEXITCODE" }
    $taskInstaller = Join-Path $taskInstallerOutput "NebulaLauncher-$taskVersion-win-x64-setup.exe"
    Assert-NoReparsePoint $taskInstaller
    # Official Setup can use an x86 bootstrap around its x64 installation engine.
    $taskInstallerMachine = Assert-PeImage $taskInstaller @(0x014c, 0x8664)
    $taskInstallerSignature = Get-AuthenticodeSignature -LiteralPath $taskInstaller
    if ($taskInstallerSignature.Status -ne 'NotSigned') { throw 'This candidate must remain explicitly unsigned.' }
    $taskInstallerVersionInfo = (Get-Item -LiteralPath $taskInstaller).VersionInfo
    # Inno reserves padded string resources; numeric PE fields remain exact.
    $taskInstallerNumericVersion = @($taskInstallerVersionInfo.FileMajorPart, $taskInstallerVersionInfo.FileMinorPart,
        $taskInstallerVersionInfo.FileBuildPart, $taskInstallerVersionInfo.FilePrivatePart) -join '.'
    if ($taskInstallerVersionInfo.ProductVersion.Trim() -cne $taskVersion -or $taskInstallerNumericVersion -cne $taskNumericVersion) {
        throw 'Compiled installer product version differs from the candidate.'
    }
    $taskFinalRevision = $null
    $taskFinalDirty = $null
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $taskGitRevision = & git rev-parse HEAD 2>$null
        if ($LASTEXITCODE -eq 0) {
            $taskFinalRevision = [string]$taskGitRevision
            $taskGitStatus = @(& git status --porcelain 2>$null)
            if ($LASTEXITCODE -ne 0) { throw 'Unable to read final source status.' }
            $taskFinalDirty = $taskGitStatus.Count -gt 0
        }
    }
    if ($taskFinalRevision -cne $taskAppManifest.SourceRevision) { throw 'Source revision changed during installer compilation.' }
    $taskInstallerHash = Get-Sha256 $taskInstaller
    $taskHelperHash = Get-Sha256 $taskHelper
    $taskBuildInputs = @($taskInstallerScript, (Join-Path $PSScriptRoot 'build-installer.ps1'),
        (Join-Path $PSScriptRoot 'publish-release.ps1'), (Join-Path $PSScriptRoot 'release-runtime.ps1'),
        (Join-Path $PSScriptRoot 'generate-installer-art.ps1'),
        (Join-Path $taskRoot 'Directory.Build.props'), $taskProfile, $taskAppProject, $taskHelperProject,
        (Join-Path $taskRoot 'licenses/InnoSetup-7.1.0-LICENSE.txt'), (Join-Path $taskRoot 'LICENSE'))
    $taskBuildInputs += @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'packaging/windows') -File -Recurse | ForEach-Object { $_.FullName })
    $taskBuildInputs += @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'src') -File -Recurse -Filter 'packages.release.lock.json' | ForEach-Object { $_.FullName })
    $taskBuildInputs += @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'src') -File -Recurse -Filter 'packages.maintenance.lock.json' | ForEach-Object { $_.FullName })
    $taskInstallerManifest = [ordered]@{
        SchemaVersion = 1
        Kind = 'local-installer-candidate'
        ProductId = $taskProductId
        Version = $taskVersion
        NumericVersion = $taskNumericVersion
        SourceRevision = $taskAppManifest.SourceRevision
        SourceDirty = ($taskAppManifest.SourceDirty -eq $true -or $taskFinalDirty -eq $true)
        SdkVersion = $taskAppManifest.SdkVersion
        RuntimeIdentifier = 'win-x64'
        RuntimeVersion = $taskRuntimeVersion
        SelfContained = $false
        DeploymentModel = 'framework-dependent'
        RollForward = 'LatestPatch'
        RuntimePrerequisite = $taskPrerequisite
        RuntimeInstallerVerification = $taskRuntimeVerification
        Signed = $false
        InstallerBootstrapMachine = ('0x{0:X4}' -f $taskInstallerMachine)
        CleanMachineValidated = $false
        CreatedUtc = [DateTime]::UtcNow.ToString('o')
        ApplicationManifest = [ordered]@{ Path = '../manifest.json'; Sha256 = Get-Sha256 $taskManifestPath; FileCount = @($taskAppManifest.Files).Count }
        Maintenance = [ordered]@{ Path = '../maintenance/NebulaLauncher.Maintenance.exe'; Sha256 = $taskHelperHash; Length = (Get-Item -LiteralPath $taskHelper).Length; SingleFile = $true; SelfContained = $false; BundleEntryCount = $taskBundle.EntryCount }
        Compiler = [ordered]@{ Name = 'Inno Setup'; Version = $taskCompilerVersion; Sha256 = $taskCompilerHash; Signer = $taskSignature.SignerCertificate.Subject; AuthenticodeVerified = $true }
        BuildInputs = @($taskBuildInputs | Sort-Object -Unique | ForEach-Object {
            [ordered]@{ Path = $_.Substring($taskRoot.Length + 1).Replace('\', '/'); Sha256 = Get-Sha256 $_ }
        })
        Files = @([ordered]@{ Path = [IO.Path]::GetFileName($taskInstaller); Sha256 = $taskInstallerHash; Length = (Get-Item -LiteralPath $taskInstaller).Length })
    }
    $taskInstallerManifestPath = Join-Path $taskInstallerOutput 'installer-manifest.json'
    [IO.File]::WriteAllText($taskInstallerManifestPath, ($taskInstallerManifest | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    $taskSums = $taskInstallerHash + '  ' + [IO.Path]::GetFileName($taskInstaller) + "`n" +
        (Get-Sha256 $taskInstallerManifestPath) + '  installer-manifest.json' + "`n"
    [IO.File]::WriteAllText((Join-Path $taskInstallerOutput 'SHA256SUMS.txt'), $taskSums, [Text.UTF8Encoding]::new($false))
    Write-Host "Verified local installer candidate: $taskInstaller"
    Write-Host 'Installer compiled only; installation, upgrade and removal are not executed.'
    [pscustomobject]@{ CandidateDirectory = $taskCandidate; InstallerPath = $taskInstaller; ManifestPath = $taskInstallerManifestPath; Sha256 = $taskInstallerHash }
}
finally {
    Pop-Location
    foreach ($taskKey in $taskPreviousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($taskKey, $taskPreviousEnvironment[$taskKey], 'Process')
    }
}
