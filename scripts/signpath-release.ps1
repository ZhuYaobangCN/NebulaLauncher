param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('PrepareUnsignedPayload', 'BuildInstallerFromSignedPayload', 'FinalizeSignedInstaller')]
    [string]$Action,
    [switch]$Offline,
    [string]$CompilerPath,
    [string]$CandidateDirectory,
    [string]$SignedPayloadZip,
    [string]$SignedInstallerPath,
    [switch]$AllowTestCertificate,
    [string]$ExpectedSignerPattern = 'SignPath Foundation',
    [string]$GitHubOutputPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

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

$taskFirstPartyPayloadEntries = @(
    'application/NebulaLauncher.App.exe',
    'application/NebulaLauncher.App.dll',
    'application/NebulaLauncher.Application.dll',
    'application/NebulaLauncher.Core.dll',
    'application/NebulaLauncher.Infrastructure.Windows.dll',
    'maintenance/NebulaLauncher.Maintenance.exe'
)

function Write-GitHubOutput {
    param([string]$Key, [string]$Value)
    if (![string]::IsNullOrWhiteSpace($GitHubOutputPath)) {
        Add-Content -LiteralPath $GitHubOutputPath -Value "$Key=$Value" -Encoding UTF8
    }
}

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

function Assert-PayloadPeImage {
    param([string]$Path, [string]$EntryPath)
    if ($EntryPath.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase)) {
        $null = Assert-PeImage $Path @(0x8664)
    }
    else {
        $null = Assert-PeImage $Path @(0x014c, 0x8664)
    }
}

function Get-Sha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Assert-SignedAuthenticode {
    param([string]$Path, [switch]$AllowTest, [string]$SignerPattern)
    Assert-NoReparsePoint $Path
    $taskSig = Get-AuthenticodeSignature -LiteralPath $Path
    if ($null -eq $taskSig.SignerCertificate) {
        throw "Expected Authenticode signature certificate on: $Path (Status=$($taskSig.Status))"
    }
    if ($AllowTest) {
        if ($taskSig.Status -eq 'NotSigned' -or $taskSig.Status -eq 'HashMismatch') {
            throw "Invalid test signature on ${Path}: Status=$($taskSig.Status)"
        }
    }
    else {
        if ($taskSig.Status -ne 'Valid') {
            throw "Authenticode signature is not Valid on ${Path}: Status=$($taskSig.Status); Message=$($taskSig.StatusMessage)"
        }
        if (![string]::IsNullOrWhiteSpace($SignerPattern) -and $taskSig.SignerCertificate.Subject -notmatch $SignerPattern) {
            throw "Authenticode signer '$($taskSig.SignerCertificate.Subject)' does not match '$SignerPattern' on $Path"
        }
        if ($null -eq $taskSig.TimeStamperCertificate) {
            throw "Missing RFC 3161 timestamp on release-signed binary: $Path"
        }
    }
    return [ordered]@{
        Status = [string]$taskSig.Status
        Signer = [string]$taskSig.SignerCertificate.Subject
        Thumbprint = [string]$taskSig.SignerCertificate.Thumbprint
        Timestamped = ($null -ne $taskSig.TimeStamperCertificate)
        TimeStamper = if ($null -ne $taskSig.TimeStamperCertificate) { [string]$taskSig.TimeStamperCertificate.Subject } else { $null }
    }
}

function Assert-VerifiedCompiler {
    Assert-NoReparsePoint $CompilerPath
    $taskSignature = Get-AuthenticodeSignature -LiteralPath $CompilerPath
    if ($taskSignature.Status -ne 'Valid' -or !$taskSignature.SignerCertificate -or
        $taskSignature.SignerCertificate.Subject -notmatch '(?:^|,\s*)CN=Pyrsys B\.V\.(?:,|$)') {
        throw 'Use the verified official Inno Setup compiler signed by Pyrsys B.V.'
    }
    $taskDetectedCompilerVersion = [string](& $CompilerPath --version)
    if ($LASTEXITCODE -ne 0 -or $taskDetectedCompilerVersion.Trim() -cne $taskCompilerVersion) { throw "Inno Setup $taskCompilerVersion is required." }
    return [ordered]@{
        Name = 'Inno Setup'
        Version = $taskCompilerVersion
        Sha256 = Get-Sha256 $CompilerPath
        Signer = [string]$taskSignature.SignerCertificate.Subject
        AuthenticodeVerified = $true
    }
}

function Invoke-CheckedDotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { throw "dotnet command failed with exit code $LASTEXITCODE" }
}

function Assert-LegacyCleanupCompatibility {
    param([string]$ApplicationDirectory)
    $taskLegacyCount = 0
    $taskLegacyPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($taskLine in (Get-Content -LiteralPath (Join-Path $taskRoot 'packaging/windows/LegacyRuntimeFiles.iss') -Encoding UTF8)) {
        if ($taskLine -match "^\s*Entries\.Add\('([^'|]+)\|([a-f0-9|]+)'\);$") {
            $taskRelative = $Matches[1]
            $taskHashes = $Matches[2].Split('|')
            if ($taskRelative.Contains('..') -or $taskRelative.Contains(':') -or $taskRelative.StartsWith('\') -or
                !$taskLegacyPaths.Add($taskRelative) -or @($taskHashes | Where-Object { $_ -cnotmatch '^[a-f0-9]{64}$' }).Count -gt 0 -or
                (Test-Path -LiteralPath (Join-Path $ApplicationDirectory $taskRelative))) {
                throw "Legacy runtime cleanup overlaps or has invalid data: $taskRelative"
            }
            $taskLegacyCount++
        }
    }
    if ($taskLegacyCount -lt 400) { throw 'Legacy runtime cleanup manifest is incomplete.' }
}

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
    if ($Action -eq 'PrepareUnsignedPayload') {
        $taskPublishResults = @()
        & (Join-Path $PSScriptRoot 'publish-release.ps1') -Offline:$Offline | ForEach-Object {
            if ($_ -isnot [string] -and $_.CandidateDirectory -and $_.PublishDirectory -and $_.ManifestPath) {
                $taskPublishResults += $_
            }
            else { Write-Host $_ }
        }
        if ($taskPublishResults.Count -ne 1) { throw 'Release publishing did not return one structured candidate result.' }
        $taskPublishResult = $taskPublishResults[0]
        $taskCandidate = [IO.Path]::GetFullPath($taskPublishResult.CandidateDirectory)
        $taskApplication = [IO.Path]::GetFullPath($taskPublishResult.PublishDirectory)
        $taskManifestPath = [IO.Path]::GetFullPath($taskPublishResult.ManifestPath)
        $taskAppManifest = Get-Content -LiteralPath $taskManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

        $taskMaintenance = Join-Path $taskCandidate 'maintenance'
        $taskSigningDir = Join-Path $taskCandidate 'signing'
        New-Item -ItemType Directory -Path $taskMaintenance, $taskSigningDir | Out-Null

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
        $null = Assert-FrameworkDependentBundle $taskHelper $taskRuntimeVersion

        $taskZipPath = Join-Path $taskSigningDir 'unsigned-binaries.zip'
        $taskPayloadRecords = @()
        $taskArchive = [IO.Compression.ZipFile]::Open($taskZipPath, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($taskEntryPath in $taskFirstPartyPayloadEntries) {
                $taskSourcePath = Join-Path $taskCandidate ($taskEntryPath.Replace('/', '\'))
                Assert-NoReparsePoint $taskSourcePath
                if (!(Test-Path -LiteralPath $taskSourcePath -PathType Leaf)) { throw "Missing first-party payload file: $taskEntryPath" }
                Assert-PayloadPeImage $taskSourcePath $taskEntryPath
                $taskEntry = $taskArchive.CreateEntry($taskEntryPath, [IO.Compression.CompressionLevel]::Optimal)
                $taskIn = [IO.File]::OpenRead($taskSourcePath)
                try {
                    $taskOut = $taskEntry.Open()
                    try { $taskIn.CopyTo($taskOut) }
                    finally { $taskOut.Dispose() }
                }
                finally { $taskIn.Dispose() }
                $taskPayloadRecords += [ordered]@{
                    Path = $taskEntryPath
                    Length = (Get-Item -LiteralPath $taskSourcePath).Length
                    Sha256 = Get-Sha256 $taskSourcePath
                    ProductVersion = [string](Get-Item -LiteralPath $taskSourcePath).VersionInfo.ProductVersion
                }
            }
        }
        finally { $taskArchive.Dispose() }

        $taskPayloadManifest = [ordered]@{
            SchemaVersion = 1
            Kind = 'signpath-unsigned-binaries'
            Version = $taskVersion
            NumericVersion = $taskNumericVersion
            ProductVersion = $taskAppManifest.ProductVersion
            SourceRevision = $taskAppManifest.SourceRevision
            SourceDirty = $taskAppManifest.SourceDirty
            ZipSha256 = Get-Sha256 $taskZipPath
            Files = $taskPayloadRecords
        }
        $taskPayloadManifestPath = Join-Path $taskSigningDir 'unsigned-payload-manifest.json'
        [IO.File]::WriteAllText($taskPayloadManifestPath, ($taskPayloadManifest | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))

        Write-GitHubOutput 'candidate_dir' $taskCandidate
        Write-GitHubOutput 'unsigned_binaries_zip' $taskZipPath
        Write-GitHubOutput 'version' $taskVersion
        Write-GitHubOutput 'numeric_version' $taskNumericVersion
        Write-Host "Prepared SignPath unsigned payload: $taskZipPath ($($taskPayloadRecords.Count) first-party PE files)"
        [pscustomobject]@{ CandidateDirectory = $taskCandidate; UnsignedPayloadZip = $taskZipPath; PayloadManifestPath = $taskPayloadManifestPath }
        return
    }

    if ($Action -eq 'BuildInstallerFromSignedPayload') {
        if ([string]::IsNullOrWhiteSpace($CandidateDirectory) -or [string]::IsNullOrWhiteSpace($SignedPayloadZip)) {
            throw 'CandidateDirectory and SignedPayloadZip are required for BuildInstallerFromSignedPayload.'
        }
        $taskCandidate = [IO.Path]::GetFullPath($CandidateDirectory)
        $taskSignedZip = [IO.Path]::GetFullPath($SignedPayloadZip)
        Assert-NoReparsePoint $taskCandidate
        Assert-NoReparsePoint $taskSignedZip
        $null = Assert-VerifiedCompiler

        $taskApplication = Join-Path $taskCandidate 'application'
        $taskMaintenance = Join-Path $taskCandidate 'maintenance'
        $taskManifestPath = Join-Path $taskCandidate 'manifest.json'
        $taskAppManifest = Get-Content -LiteralPath $taskManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

        $taskExtractDir = Join-Path $taskCandidate 'signing/signed-binaries'
        if (Test-Path -LiteralPath $taskExtractDir) { Remove-Item -LiteralPath $taskExtractDir -Recurse -Force }
        New-Item -ItemType Directory -Path $taskExtractDir | Out-Null

        $taskExpectedSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($taskName in $taskFirstPartyPayloadEntries) { $null = $taskExpectedSet.Add($taskName) }
        $taskExtractedSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

        $taskArchive = [IO.Compression.ZipFile]::OpenRead($taskSignedZip)
        try {
            foreach ($taskEntry in $taskArchive.Entries) {
                $taskNorm = $taskEntry.FullName.Replace('\', '/')
                if ($taskNorm.EndsWith('/')) { continue }
                if (!$taskExpectedSet.Contains($taskNorm) -or !$taskExtractedSet.Add($taskNorm)) {
                    throw "Unexpected or duplicate entry in signed payload zip: $taskNorm"
                }
                $taskOutPath = Join-Path $taskExtractDir ($taskNorm.Replace('/', '\'))
                $taskParent = [IO.Path]::GetDirectoryName($taskOutPath)
                New-Item -ItemType Directory -Force -Path $taskParent | Out-Null
                $taskIn = $taskEntry.Open()
                try {
                    $taskOut = [IO.File]::Create($taskOutPath)
                    try { $taskIn.CopyTo($taskOut) }
                    finally { $taskOut.Dispose() }
                }
                finally { $taskIn.Dispose() }
            }
        }
        finally { $taskArchive.Dispose() }

        if ($taskExtractedSet.Count -ne $taskFirstPartyPayloadEntries.Count) {
            throw "Signed payload zip is incomplete: expected $($taskFirstPartyPayloadEntries.Count), got $($taskExtractedSet.Count)."
        }

        $taskPayloadManifestPath = Join-Path $taskCandidate 'signing/unsigned-payload-manifest.json'
        $taskPayloadManifest = Get-Content -LiteralPath $taskPayloadManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $taskExpectedProductVersions = @{}
        foreach ($taskRec in $taskPayloadManifest.Files) { $taskExpectedProductVersions[[string]$taskRec.Path] = [string]$taskRec.ProductVersion }

        $taskBinarySignatures = @()
        foreach ($taskEntryPath in $taskFirstPartyPayloadEntries) {
            $taskSignedFile = Join-Path $taskExtractDir ($taskEntryPath.Replace('/', '\'))
            Assert-PayloadPeImage $taskSignedFile $taskEntryPath
            $taskExpectedPv = $taskExpectedProductVersions[$taskEntryPath]
            if ([string](Get-Item -LiteralPath $taskSignedFile).VersionInfo.ProductVersion -cne $taskExpectedPv) {
                throw "Signed file ProductVersion differs from candidate: $taskEntryPath"
            }
            $taskSigInfo = Assert-SignedAuthenticode $taskSignedFile -AllowTest:$AllowTestCertificate -SignerPattern $ExpectedSignerPattern
            if ($taskEntryPath -eq 'maintenance/NebulaLauncher.Maintenance.exe') {
                $null = Assert-FrameworkDependentBundle $taskSignedFile $taskRuntimeVersion
            }
            $taskDestination = Join-Path $taskCandidate ($taskEntryPath.Replace('/', '\'))
            Copy-Item -LiteralPath $taskSignedFile -Destination $taskDestination -Force
            $taskBinarySignatures += [ordered]@{
                Path = $taskEntryPath
                Length = (Get-Item -LiteralPath $taskDestination).Length
                Sha256 = Get-Sha256 $taskDestination
                Authenticode = $taskSigInfo
            }
        }

        # Recompute application manifest after integrating verified signed first-party binaries.
        $taskAppFiles = @(Get-ChildItem -LiteralPath $taskApplication -File -Recurse | Sort-Object FullName)
        Assert-FrameworkDependentConfiguration (Get-Content -LiteralPath (Join-Path $taskApplication 'NebulaLauncher.App.runtimeconfig.json') -Raw -Encoding UTF8 | ConvertFrom-Json) (Get-Content -LiteralPath (Join-Path $taskApplication 'NebulaLauncher.App.deps.json') -Raw -Encoding UTF8 | ConvertFrom-Json) $taskRuntimeVersion
        Assert-NoBundledRuntimeFiles @($taskAppFiles | ForEach-Object { $_.FullName })
        $taskUpdatedManifest = [ordered]@{
            SchemaVersion = $taskAppManifest.SchemaVersion
            Kind = $taskAppManifest.Kind
            Version = $taskAppManifest.Version
            ProductVersion = $taskAppManifest.ProductVersion
            SourceRevision = $taskAppManifest.SourceRevision
            SourceDirty = $taskAppManifest.SourceDirty
            SdkVersion = $taskAppManifest.SdkVersion
            RuntimeIdentifier = $taskAppManifest.RuntimeIdentifier
            RuntimeVersion = $taskAppManifest.RuntimeVersion
            SelfContained = $taskAppManifest.SelfContained
            DeploymentModel = $taskAppManifest.DeploymentModel
            RollForward = $taskAppManifest.RollForward
            RuntimePrerequisite = $taskAppManifest.RuntimePrerequisite
            SignedBinaries = (!$AllowTestCertificate)
            TestSignedBinaries = [bool]$AllowTestCertificate
            SigningProvider = 'SignPath Foundation'
            SignedBinaryRecords = $taskBinarySignatures
            InstallerIncluded = $false
            CleanMachineValidated = $false
            CreatedUtc = $taskAppManifest.CreatedUtc
            SignedManifestUpdatedUtc = [DateTime]::UtcNow.ToString('o')
            Files = @($taskAppFiles | ForEach-Object {
                [ordered]@{
                    Path = $_.FullName.Substring($taskApplication.Length + 1).Replace('\', '/')
                    Length = $_.Length
                    Sha256 = Get-Sha256 $_.FullName
                }
            })
        }
        [IO.File]::WriteAllText($taskManifestPath, ($taskUpdatedManifest | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))

        $taskRuntimeVerification = Get-VerifiedRuntimeInstaller $taskPrerequisite (Join-Path $taskRoot 'work/tools/dotnet-runtime') -Offline:$Offline
        $taskRuntimeVerificationPath = Join-Path $taskCandidate 'signing/runtime-verification.json'
        [IO.File]::WriteAllText($taskRuntimeVerificationPath, ($taskRuntimeVerification | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))

        Assert-LegacyCleanupCompatibility $taskApplication
        $taskHelper = Join-Path $taskMaintenance 'NebulaLauncher.Maintenance.exe'
        $taskUnsignedInstallerDir = Join-Path $taskCandidate 'signing/unsigned-installer'
        if (Test-Path -LiteralPath $taskUnsignedInstallerDir) { Remove-Item -LiteralPath $taskUnsignedInstallerDir -Recurse -Force }
        New-Item -ItemType Directory -Path $taskUnsignedInstallerDir | Out-Null

        $taskCompilerArguments = @('--quiet', '--no-ide-signtools', '--no-signing', "--define=AppSource=$taskApplication",
            "--define=MaintenanceSource=$taskHelper", "--define=InstallerOutput=$taskUnsignedInstallerDir",
            "--define=AppVersion=$taskVersion", "--define=NumericVersion=$taskNumericVersion",
            "--define=AppRuntimeConfigSha256=$(Get-Sha256 (Join-Path $taskApplication 'NebulaLauncher.App.runtimeconfig.json'))",
            "--define=RuntimeVersion=$taskRuntimeVersion", "--define=RuntimeInstallerUrl=$($taskPrerequisite.Installer.Url)",
            "--define=RuntimeInstallerSha256=$($taskPrerequisite.Installer.Sha256)",
            "--define=RuntimeInstallerFileName=$($taskPrerequisite.Installer.FileName)", $taskInstallerScript)
        & $CompilerPath @taskCompilerArguments | ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed with exit code $LASTEXITCODE" }

        $taskUnsignedInstaller = Join-Path $taskUnsignedInstallerDir "NebulaLauncher-$taskVersion-win-x64-setup.exe"
        Assert-NoReparsePoint $taskUnsignedInstaller
        $null = Assert-PeImage $taskUnsignedInstaller @(0x014c, 0x8664)
        $taskInstallerVersionInfo = (Get-Item -LiteralPath $taskUnsignedInstaller).VersionInfo
        $taskInstallerNumericVersion = @($taskInstallerVersionInfo.FileMajorPart, $taskInstallerVersionInfo.FileMinorPart,
            $taskInstallerVersionInfo.FileBuildPart, $taskInstallerVersionInfo.FilePrivatePart) -join '.'
        if ($taskInstallerVersionInfo.ProductVersion.Trim() -cne $taskVersion -or $taskInstallerNumericVersion -cne $taskNumericVersion) {
            throw 'Compiled installer product version differs from the candidate.'
        }

        Write-GitHubOutput 'unsigned_installer_path' $taskUnsignedInstaller
        Write-GitHubOutput 'installer_filename' ([IO.Path]::GetFileName($taskUnsignedInstaller))
        Write-Host "Compiled unsigned installer from signed first-party binaries: $taskUnsignedInstaller"
        [pscustomobject]@{ CandidateDirectory = $taskCandidate; UnsignedInstallerPath = $taskUnsignedInstaller }
        return
    }

    if ($Action -eq 'FinalizeSignedInstaller') {
        if ([string]::IsNullOrWhiteSpace($CandidateDirectory) -or [string]::IsNullOrWhiteSpace($SignedInstallerPath)) {
            throw 'CandidateDirectory and SignedInstallerPath are required for FinalizeSignedInstaller.'
        }
        $taskCandidate = [IO.Path]::GetFullPath($CandidateDirectory)
        $taskSignedInput = [IO.Path]::GetFullPath($SignedInstallerPath)
        Assert-NoReparsePoint $taskCandidate
        Assert-NoReparsePoint $taskSignedInput
        $taskCompilerInfo = Assert-VerifiedCompiler

        $taskManifestPath = Join-Path $taskCandidate 'manifest.json'
        $taskAppManifest = Get-Content -LiteralPath $taskManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $taskHelper = Join-Path $taskCandidate 'maintenance/NebulaLauncher.Maintenance.exe'
        $taskBundle = Assert-FrameworkDependentBundle $taskHelper $taskRuntimeVersion
        $taskRuntimeVerificationPath = Join-Path $taskCandidate 'signing/runtime-verification.json'
        $taskRuntimeVerification = Get-Content -LiteralPath $taskRuntimeVerificationPath -Raw -Encoding UTF8 | ConvertFrom-Json

        $taskInstallerMachine = Assert-PeImage $taskSignedInput @(0x014c, 0x8664)
        $taskInstallerVersionInfo = (Get-Item -LiteralPath $taskSignedInput).VersionInfo
        $taskInstallerNumericVersion = @($taskInstallerVersionInfo.FileMajorPart, $taskInstallerVersionInfo.FileMinorPart,
            $taskInstallerVersionInfo.FileBuildPart, $taskInstallerVersionInfo.FilePrivatePart) -join '.'
        if ($taskInstallerVersionInfo.ProductVersion.Trim() -cne $taskVersion -or $taskInstallerNumericVersion -cne $taskNumericVersion) {
            throw 'Signed installer product version differs from the candidate.'
        }
        $taskInstallerSig = Assert-SignedAuthenticode $taskSignedInput -AllowTest:$AllowTestCertificate -SignerPattern $ExpectedSignerPattern

        $taskInstallerOutput = Join-Path $taskCandidate 'installer'
        if (Test-Path -LiteralPath $taskInstallerOutput) { Remove-Item -LiteralPath $taskInstallerOutput -Recurse -Force }
        New-Item -ItemType Directory -Path $taskInstallerOutput | Out-Null

        $taskFinalInstallerName = "NebulaLauncher-$taskVersion-win-x64-setup.exe"
        $taskFinalInstallerPath = Join-Path $taskInstallerOutput $taskFinalInstallerName
        Copy-Item -LiteralPath $taskSignedInput -Destination $taskFinalInstallerPath -Force
        $taskFinalHash = Get-Sha256 $taskFinalInstallerPath

        $taskBuildInputs = @($taskInstallerScript, (Join-Path $PSScriptRoot 'build-installer.ps1'),
            (Join-Path $PSScriptRoot 'signpath-release.ps1'),
            (Join-Path $PSScriptRoot 'publish-release.ps1'), (Join-Path $PSScriptRoot 'release-runtime.ps1'),
            (Join-Path $PSScriptRoot 'generate-installer-art.ps1'),
            (Join-Path $taskRoot 'Directory.Build.props'), $taskProfile, $taskAppProject, $taskHelperProject,
            (Join-Path $taskRoot 'licenses/InnoSetup-7.1.0-LICENSE.txt'), (Join-Path $taskRoot 'LICENSE'))
        $taskBuildInputs += @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'packaging/windows') -File -Recurse | ForEach-Object { $_.FullName })
        $taskBuildInputs += @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'src') -File -Recurse -Filter 'packages.release.lock.json' | ForEach-Object { $_.FullName })
        $taskBuildInputs += @(Get-ChildItem -LiteralPath (Join-Path $taskRoot 'src') -File -Recurse -Filter 'packages.maintenance.lock.json' | ForEach-Object { $_.FullName })

        $taskInstallerManifest = [ordered]@{
            SchemaVersion = 1
            Kind = 'signpath-signed-installer-candidate'
            ProductId = $taskProductId
            Version = $taskVersion
            NumericVersion = $taskNumericVersion
            SourceRevision = $taskAppManifest.SourceRevision
            SourceDirty = $taskAppManifest.SourceDirty
            SdkVersion = $taskAppManifest.SdkVersion
            RuntimeIdentifier = 'win-x64'
            RuntimeVersion = $taskRuntimeVersion
            SelfContained = $false
            DeploymentModel = 'framework-dependent'
            RollForward = 'LatestPatch'
            RuntimePrerequisite = $taskPrerequisite
            RuntimeInstallerVerification = $taskRuntimeVerification
            Signed = (!$AllowTestCertificate)
            TestSigned = [bool]$AllowTestCertificate
            SigningProvider = 'SignPath Foundation'
            Authenticode = $taskInstallerSig
            InstallerBootstrapMachine = ('0x{0:X4}' -f $taskInstallerMachine)
            CleanMachineValidated = $false
            CreatedUtc = [DateTime]::UtcNow.ToString('o')
            ApplicationManifest = [ordered]@{ Path = '../manifest.json'; Sha256 = Get-Sha256 $taskManifestPath; FileCount = @($taskAppManifest.Files).Count }
            Maintenance = [ordered]@{ Path = '../maintenance/NebulaLauncher.Maintenance.exe'; Sha256 = Get-Sha256 $taskHelper; Length = (Get-Item -LiteralPath $taskHelper).Length; SingleFile = $true; SelfContained = $false; BundleEntryCount = $taskBundle.EntryCount }
            Compiler = $taskCompilerInfo
            BuildInputs = @($taskBuildInputs | Sort-Object -Unique | ForEach-Object {
                [ordered]@{ Path = $_.Substring($taskRoot.Length + 1).Replace('\', '/'); Sha256 = Get-Sha256 $_ }
            })
            Files = @([ordered]@{ Path = $taskFinalInstallerName; Sha256 = $taskFinalHash; Length = (Get-Item -LiteralPath $taskFinalInstallerPath).Length })
        }
        $taskInstallerManifestPath = Join-Path $taskInstallerOutput 'installer-manifest.json'
        [IO.File]::WriteAllText($taskInstallerManifestPath, ($taskInstallerManifest | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))

        $taskSums = $taskFinalHash + '  ' + $taskFinalInstallerName + "`n" +
            (Get-Sha256 $taskInstallerManifestPath) + '  installer-manifest.json' + "`n"
        [IO.File]::WriteAllText((Join-Path $taskInstallerOutput 'SHA256SUMS.txt'), $taskSums, [Text.UTF8Encoding]::new($false))

        Write-GitHubOutput 'signed_installer_path' $taskFinalInstallerPath
        Write-GitHubOutput 'installer_sha256' $taskFinalHash
        Write-GitHubOutput 'installer_manifest_path' $taskInstallerManifestPath
        Write-Host "Finalized SignPath-signed installer: $taskFinalInstallerPath (SHA256=$taskFinalHash)"
        [pscustomobject]@{ CandidateDirectory = $taskCandidate; InstallerPath = $taskFinalInstallerPath; ManifestPath = $taskInstallerManifestPath; Sha256 = $taskFinalHash }
        return
    }
}
finally {
    Pop-Location
    foreach ($taskKey in $taskPreviousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($taskKey, $taskPreviousEnvironment[$taskKey], 'Process')
    }
}
