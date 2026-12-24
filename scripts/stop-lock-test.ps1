param([Parameter(Mandatory = $true)][string]$ReceiptPath)

$ErrorActionPreference = 'Stop'
$taskRepoRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$taskReceiptRoot = [IO.Path]::GetFullPath((Join-Path $taskRepoRoot 'work/lock-test-rescue'))
$taskLogRoot = [IO.Path]::GetFullPath((Join-Path $taskRepoRoot 'work/lock-test-data/logs'))
$taskTarget = $null
$taskIdentityConfirmed = $false
$taskSessionId = $null
$taskLogPath = $null

function Assert-NoReparsePath {
    param([string]$Path)
    $taskEntry = Get-Item -LiteralPath $Path -Force
    while ($null -ne $taskEntry) {
        if (($taskEntry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Rescue paths cannot contain reparse points.' }
        if ([string]::Equals($taskEntry.FullName, $taskRepoRoot, [StringComparison]::OrdinalIgnoreCase)) { return }
        if ($taskEntry -is [IO.FileInfo]) { $taskEntry = $taskEntry.Directory } else { $taskEntry = $taskEntry.Parent }
    }
    throw 'The rescue path must remain inside this repository.'
}

function Write-RescueRecord {
    param([string]$EventName, [bool]$Success, [string]$Reason)
    if ($null -eq $taskLogPath) { return }
    try {
        $taskRecord = [ordered]@{ TimestampUtc = [DateTime]::UtcNow.ToString('o'); Event = $EventName; Success = $Success; Reason = $Reason; SessionId = $taskSessionId }
        [IO.File]::AppendAllText($taskLogPath, (($taskRecord | ConvertTo-Json -Compress) + [Environment]::NewLine), [Text.UTF8Encoding]::new($false))
    }
    catch { } # Rescue never depends on writing a diagnostic file.
}

function Assert-PinnedTargetIdentity {
    if ($null -eq $taskTarget -or $taskTarget.HasExited) { return $false }
    if ($taskTarget.Id -ne $taskExpectedProcessId -or $taskTarget.StartTime.ToUniversalTime().Ticks -ne $taskExpectedStartUtc.Ticks -or
        ![string]::Equals([IO.Path]::GetFullPath($taskTarget.Path), $taskExpectedExecutable, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The process identity differs from the receipt; termination was refused.'
    }
    return $true
}

function Stop-PinnedTarget {
    if (!(Assert-PinnedTargetIdentity)) { Write-RescueRecord 'rescue.target-already-exited' $true 'No process was terminated.'; return }
    $taskTarget.Kill()
    $taskExited = $taskTarget.WaitForExit(5000)
    Write-RescueRecord 'rescue.target-stopped' $taskExited 'The receipt-owned test process only.'
    if (!$taskExited) { throw 'The receipt-owned test process did not exit.' }
}

try {
    $taskFullReceipt = [IO.Path]::GetFullPath($ReceiptPath)
    if (![string]::Equals([IO.Path]::GetDirectoryName($taskFullReceipt), $taskReceiptRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The receipt must be directly inside work/lock-test-rescue.'
    }
    $taskResolvedReceipt = (Resolve-Path -LiteralPath $taskFullReceipt).ProviderPath
    if (![string]::Equals($taskResolvedReceipt, $taskFullReceipt, [StringComparison]::OrdinalIgnoreCase)) { throw 'The receipt resolved to an unexpected path.' }
    Assert-NoReparsePath $taskResolvedReceipt
    $taskReceipt = [IO.File]::ReadAllText($taskResolvedReceipt) | ConvertFrom-Json
    $taskReceiptGuid = [Guid]::Empty
    if ($taskReceipt.SchemaVersion -ne 1 -or ![Guid]::TryParseExact([string]$taskReceipt.SessionId, 'D', [ref]$taskReceiptGuid)) {
        throw 'The rescue receipt schema is invalid.'
    }
    $taskSessionId = $taskReceiptGuid.ToString('D')
    if (![string]::Equals([IO.Path]::GetFileName($taskResolvedReceipt), ($taskSessionId + '.json'), [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The receipt filename does not match its session identity.'
    }
    $taskExpectedProcessId = [int]$taskReceipt.ProcessId
    if ($taskExpectedProcessId -le 0 -or $taskExpectedProcessId -eq $PID) { throw 'Invalid target process ID.' }
    $taskExpectedStartUtc = [DateTime]::ParseExact([string]$taskReceipt.StartTimeUtc, 'o', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
    if ($taskExpectedStartUtc.Kind -ne [DateTimeKind]::Utc) { throw 'The receipt start time must be UTC.' }
    $taskExpectedExecutable = [IO.Path]::GetFullPath([string]$taskReceipt.ExecutablePath)
    $taskAllowedExecutables = @('Debug', 'Release') | ForEach-Object { [IO.Path]::GetFullPath((Join-Path $taskRepoRoot "src/NebulaLauncher.App/bin/$_/net10.0-windows/NebulaLauncher.App.exe")) }
    if ($taskAllowedExecutables -notcontains $taskExpectedExecutable) { throw 'The target executable is outside the allowed Debug/Release paths.' }
    Assert-NoReparsePath $taskExpectedExecutable
    $taskTimeout = [int]$taskReceipt.SafetyTimeoutSeconds
    if ($taskTimeout -lt 15 -or $taskTimeout -gt 180) { throw 'Invalid rescue timeout.' }
    New-Item -ItemType Directory -Force -Path $taskLogRoot | Out-Null
    Assert-NoReparsePath $taskLogRoot
    $taskLogPath = Join-Path $taskLogRoot ('lock-test-rescue-' + $taskSessionId + '.jsonl')
    if (Test-Path -LiteralPath $taskLogPath) { Assert-NoReparsePath $taskLogPath }
    $taskTarget = Get-Process -Id $taskExpectedProcessId -ErrorAction SilentlyContinue
    if ($null -eq $taskTarget) { Write-RescueRecord 'rescue.target-already-exited' $true 'No matching PID exists.'; exit 0 }
    # Pin the OS handle before checking time/path. Later PID reuse cannot retarget Kill().
    $taskPinnedHandle = $taskTarget.Handle
    if (!(Assert-PinnedTargetIdentity)) { Write-RescueRecord 'rescue.target-already-exited' $true 'Target exited before validation.'; exit 0 }
    $taskIdentityConfirmed = $true
    $taskRemainingSeconds = [Math]::Max(0, [Math]::Min($taskTimeout, ($taskExpectedStartUtc.AddSeconds($taskTimeout) - [DateTime]::UtcNow).TotalSeconds))
    $taskSafetyClock = [Diagnostics.Stopwatch]::StartNew()
    $taskReadyPath = Join-Path $taskReceiptRoot ($taskSessionId + '.ready.json')
    if (Test-Path -LiteralPath $taskReadyPath) { Assert-NoReparsePath $taskReadyPath }
    $taskReady = [ordered]@{ SessionId = $taskSessionId; ProcessId = $taskExpectedProcessId; Status = 'armed'; TimestampUtc = [DateTime]::UtcNow.ToString('o') }
    [IO.File]::WriteAllText($taskReadyPath, ($taskReady | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    Write-RescueRecord 'rescue.armed' $true 'Independent timer started; no input hooks or system lock requested.'
    while ($taskSafetyClock.Elapsed.TotalSeconds -lt $taskRemainingSeconds) {
        if ($taskTarget.HasExited) { Write-RescueRecord 'rescue.target-already-exited' $true 'Target exited normally before the deadline.'; exit 0 }
        Start-Sleep -Milliseconds 200
    }
    Stop-PinnedTarget
}
catch {
    $taskFailure = $_.Exception.Message
    if ($taskIdentityConfirmed) {
        try { Stop-PinnedTarget }
        catch { Write-RescueRecord 'rescue.cleanup-failed' $false $_.Exception.Message }
    }
    Write-RescueRecord 'rescue.failed' $false $taskFailure
    Write-Error $taskFailure -ErrorAction Continue
    exit 1
}
