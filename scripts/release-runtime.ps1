# Shared read-only assertions for framework-dependent release payloads. Dot-source from build scripts.

function Read-RuntimePrerequisite {
    param([string]$Path, [string]$MinimumVersion)
    $taskPrerequisite = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($taskPrerequisite.SchemaVersion -ne 1 -or $taskPrerequisite.RuntimeFamily -cne '10.0' -or
        $MinimumVersion -notmatch '^10\.0\.\d+$' -or $taskPrerequisite.MinimumVersion -cne $MinimumVersion -or
        $taskPrerequisite.Architecture -cne 'x64' -or $taskPrerequisite.Framework -cne 'Microsoft.WindowsDesktop.App' -or
        $taskPrerequisite.RollForward -cne 'LatestPatch' -or
        $taskPrerequisite.ReleaseMetadataUrl -cne 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json') {
        throw 'Runtime prerequisite metadata does not match the release profile.'
    }
    $taskName = "windowsdesktop-runtime-$MinimumVersion-win-x64.exe"
    if ($taskPrerequisite.Installer.FileName -cne $taskName -or
        $taskPrerequisite.Installer.Url -cne "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/$MinimumVersion/$taskName" -or
        $taskPrerequisite.Installer.Sha256 -cnotmatch '^[0-9a-f]{64}$' -or
        $taskPrerequisite.Installer.Sha512 -cnotmatch '^[0-9a-f]{128}$' -or
        $taskPrerequisite.Installer.Length -lt 1000000 -or $taskPrerequisite.Installer.Length -gt 200000000) {
        throw 'Runtime installer must use the pinned official HTTPS URL, size and hashes.'
    }
    return $taskPrerequisite
}

function Get-VerifiedRuntimeInstaller {
    param($Prerequisite, [string]$CacheDirectory, [switch]$Offline)
    $null = New-Item -ItemType Directory -Path $CacheDirectory -Force
    $taskPayload = Join-Path $CacheDirectory $Prerequisite.Installer.FileName
    if (!(Test-Path -LiteralPath $taskPayload -PathType Leaf)) {
        if ($Offline) { throw "Runtime verification cache is missing: $taskPayload. Build once online or provide the pinned official installer; it is never bundled or executed." }
        $taskPartial = $taskPayload + '.' + [Guid]::NewGuid().ToString('N') + '.download'
        try {
            Invoke-WebRequest -UseBasicParsing -Uri $Prerequisite.Installer.Url -OutFile $taskPartial
            Move-Item -LiteralPath $taskPartial -Destination $taskPayload
        }
        finally { if (Test-Path -LiteralPath $taskPartial) { Remove-Item -LiteralPath $taskPartial } }
    }
    if ((Get-Item -LiteralPath $taskPayload).Length -ne $Prerequisite.Installer.Length -or
        (Get-FileHash -LiteralPath $taskPayload -Algorithm SHA256).Hash -ne $Prerequisite.Installer.Sha256 -or
        (Get-FileHash -LiteralPath $taskPayload -Algorithm SHA512).Hash -ne $Prerequisite.Installer.Sha512) {
        throw 'Runtime verification cache does not match the pinned official payload.'
    }
    $taskSignature = Get-AuthenticodeSignature -LiteralPath $taskPayload
    if ($taskSignature.Status -ne 'Valid' -or $taskSignature.SignerCertificate.Subject -notmatch '(?:^|,\s*)O=Microsoft Corporation(?:,|$)') {
        throw 'Runtime installer must carry a valid Microsoft Authenticode signature.'
    }
    return [ordered]@{ AuthenticodeVerified = $true; Signer = $taskSignature.SignerCertificate.Subject; Sha256 = $Prerequisite.Installer.Sha256; Sha512 = $Prerequisite.Installer.Sha512; Length = $Prerequisite.Installer.Length; Bundled = $false; Executed = $false }
}

function Assert-FrameworkDependentConfiguration {
    param($Configuration, $Dependencies, [string]$MinimumVersion)
    $taskOptions = $Configuration.runtimeOptions
    if (!$taskOptions -or $taskOptions.includedFrameworks -or $taskOptions.framework -or
        $taskOptions.rollForward -cne 'LatestPatch' -or @($taskOptions.frameworks).Count -ne 2) {
        throw 'Release output must reference shared frameworks with LatestPatch roll-forward.'
    }
    foreach ($taskFramework in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')) {
        $taskMatches = @($taskOptions.frameworks | Where-Object { $_.name -ceq $taskFramework })
        if ($taskMatches.Count -ne 1 -or $taskMatches[0].version -cne $MinimumVersion) {
            throw "Shared $taskFramework minimum must be exactly $MinimumVersion."
        }
    }
    if ($Dependencies) {
        if ($Dependencies.runtimeTarget.name -cne '.NETCoreApp,Version=v10.0/win-x64') { throw 'Unexpected dependency runtime target.' }
        foreach ($taskLibrary in $Dependencies.libraries.PSObject.Properties.Name) {
            if ($taskLibrary -match '(?i)(^runtimepack\.|Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime)') {
                throw "Shared runtime files must not be included: $taskLibrary"
            }
        }
    }
}

function Assert-NoBundledRuntimeFiles {
    param([string[]]$Paths)
    foreach ($taskPath in $Paths) {
        $taskName = [IO.Path]::GetFileName($taskPath)
        if ($taskName -match '(?i)^(coreclr|clrjit|hostfxr|hostpolicy|System\.Private\.CoreLib|PresentationFramework|PresentationCore|WindowsBase|System\.Windows\.Forms(?:\.Primitives)?|wpfgfx_cor3|D3DCompiler_47_cor3|Microsoft\.VisualBasic\.Core|System\.Runtime)\.dll$' -or
            $taskName -match '(?i)^windowsdesktop-runtime-.*\.exe$') {
            throw "Framework-dependent output contains a runtime payload: $taskPath"
        }
    }
}

function Assert-FrameworkDependentBundle {
    param([string]$Path, [string]$MinimumVersion)
    # Read the .NET bundle manifest instead of executing the maintenance program.
    $taskBytes = [IO.File]::ReadAllBytes($Path)
    $taskMarker = [byte[]]@(0x8b,0x12,0x02,0xb9,0x6a,0x61,0x20,0x38,0x72,0x7b,0x93,0x02,0x14,0xd7,0xa0,0x32,
        0x13,0xf5,0xb9,0xe6,0xef,0xae,0x33,0x18,0xee,0x3b,0x2d,0xce,0x24,0xb3,0x6a,0xae)
    # The native apphost marker is in its small executable prefix, before the bundled payload.
    $taskMarkerPosition = -1
    for ($taskIndex = 8; $taskIndex -le [Math]::Min($taskBytes.Length - $taskMarker.Length, 1048576); $taskIndex++) {
        if ($taskBytes[$taskIndex] -ne $taskMarker[0]) { continue }
        $taskMatch = $true
        for ($taskPart = 1; $taskPart -lt $taskMarker.Length; $taskPart++) {
            if ($taskBytes[$taskIndex + $taskPart] -ne $taskMarker[$taskPart]) { $taskMatch = $false; break }
        }
        if ($taskMatch) {
            if ($taskMarkerPosition -ne -1) { throw 'Ambiguous maintenance bundle marker.' }
            $taskMarkerPosition = $taskIndex
        }
    }
    if ($taskMarkerPosition -lt 8) { throw 'Missing maintenance bundle marker.' }
    $taskHeader = [BitConverter]::ToInt64($taskBytes, $taskMarkerPosition - 8)
    if ($taskHeader -le 0 -or $taskHeader -ge $taskBytes.Length - 12) { throw 'Invalid maintenance bundle header.' }
    $taskStream = [IO.MemoryStream]::new($taskBytes, $false)
    $taskReader = [IO.BinaryReader]::new($taskStream)
    try {
        $taskStream.Position = $taskHeader
        $taskMajor = $taskReader.ReadUInt32()
        $taskMinor = $taskReader.ReadUInt32()
        $taskCount = $taskReader.ReadInt32()
        if ($taskMajor -ne 6 -or $taskMinor -ne 0 -or $taskCount -lt 1 -or $taskCount -gt 10000) { throw 'Unsupported maintenance bundle format.' }
        $null = $taskReader.ReadString()
        $taskDepsOffset = $taskReader.ReadInt64()
        $taskDepsSize = $taskReader.ReadInt64()
        $taskConfigOffset = $taskReader.ReadInt64()
        $taskConfigSize = $taskReader.ReadInt64()
        $null = $taskReader.ReadUInt64()
        $taskEntries = @()
        $taskSeen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        for ($taskEntryIndex = 0; $taskEntryIndex -lt $taskCount; $taskEntryIndex++) {
            $taskOffset = $taskReader.ReadInt64()
            $taskSize = $taskReader.ReadInt64()
            $taskCompressed = $taskReader.ReadInt64()
            $taskKind = $taskReader.ReadByte()
            $taskName = $taskReader.ReadString()
            if ($taskName.Length -gt 1024 -or $taskName.Contains('\') -or $taskName.Contains(':') -or
                $taskName.StartsWith('/') -or @($taskName.Split('/') | Where-Object { $_ -eq '' -or $_ -eq '.' -or $_ -eq '..' }).Count -gt 0 -or
                !$taskSeen.Add($taskName) -or $taskOffset -lt 0 -or $taskSize -lt 0 -or $taskCompressed -ne 0 -or
                $taskOffset -gt $taskHeader - $taskSize) { throw 'Invalid or compressed maintenance bundle entry.' }
            $taskEntries += [pscustomobject]@{ Path = $taskName; Offset = $taskOffset; Length = $taskSize; Kind = $taskKind }
        }
        Assert-NoBundledRuntimeFiles @($taskEntries | ForEach-Object { $_.Path })
        $taskConfig = $null
        $taskDependencies = $null
        foreach ($taskMetadata in @(
            @{ Name = 'NebulaLauncher.Maintenance.runtimeconfig.json'; Offset = $taskConfigOffset; Length = $taskConfigSize; Kind = 4 },
            @{ Name = 'NebulaLauncher.Maintenance.deps.json'; Offset = $taskDepsOffset; Length = $taskDepsSize; Kind = 3 })) {
            $taskFound = @($taskEntries | Where-Object { $_.Path -ceq $taskMetadata.Name })
            if ($taskFound.Count -ne 1 -or $taskFound[0].Offset -ne $taskMetadata.Offset -or
                $taskFound[0].Length -ne $taskMetadata.Length -or $taskFound[0].Kind -ne $taskMetadata.Kind -or
                $taskMetadata.Length -le 0 -or $taskMetadata.Length -gt 16777216) { throw 'Maintenance bundle metadata does not match its header.' }
            $taskJson = [Text.UTF8Encoding]::new($false, $true).GetString($taskBytes, [int]$taskMetadata.Offset, [int]$taskMetadata.Length) | ConvertFrom-Json
            if ($taskMetadata.Kind -eq 4) { $taskConfig = $taskJson } else { $taskDependencies = $taskJson }
        }
        Assert-FrameworkDependentConfiguration $taskConfig $taskDependencies $MinimumVersion
        return [pscustomobject]@{ EntryCount = $taskEntries.Count; Entries = $taskEntries }
    }
    finally { $taskReader.Dispose() }
}
