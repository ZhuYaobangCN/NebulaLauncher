param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [ValidateRange(15, 180)][int]$SafetyTimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
$taskRepoRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$taskExecutable = [IO.Path]::GetFullPath((Join-Path $taskRepoRoot "src/NebulaLauncher.App/bin/$Configuration/net10.0-windows/NebulaLauncher.App.exe"))
$taskDataRoot = [IO.Path]::GetFullPath((Join-Path $taskRepoRoot 'work/lock-test-data'))
$taskRescueRoot = [IO.Path]::GetFullPath((Join-Path $taskRepoRoot 'work/lock-test-rescue'))
$taskHelperScript = Join-Path $PSScriptRoot 'stop-lock-test.ps1'
$taskPowerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
$taskNewProcess = $null
$taskHelperProcess = $null
$taskExpectedStartTicks = $null

function ConvertTo-QuotedFileArgument {
    param([string]$Value)
    # These arguments are file paths, never directories with a trailing backslash.
    if ($Value.IndexOfAny([char[]]@('"', "`r", "`n", [char]0)) -ge 0 -or $Value.EndsWith('\')) {
        throw 'The test path cannot be safely represented as a Windows command-line argument.'
    }
    return '"' + $Value + '"'
}

function Assert-NoReparsePath {
    param([string]$Path)
    $taskEntry = Get-Item -LiteralPath $Path -Force
    while ($null -ne $taskEntry) {
        if (($taskEntry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "测试目录不能包含链接或重解析点：$($taskEntry.FullName)"
        }
        if ([string]::Equals($taskEntry.FullName, $taskRepoRoot, [StringComparison]::OrdinalIgnoreCase)) { return }
        if ($taskEntry -is [IO.FileInfo]) { $taskEntry = $taskEntry.Directory } else { $taskEntry = $taskEntry.Parent }
    }
    throw 'The test path must remain inside this repository.'
}

function Stop-CreatedTestProcess {
    if ($null -eq $taskNewProcess -or $taskNewProcess.HasExited) { return }
    # The Start-Process object owns a handle to the process that this script created.
    # Keep that handle pinned; do not reopen by PID or stop unrelated instances.
    $taskPinnedHandle = $taskNewProcess.Handle
    if (![string]::Equals([IO.Path]::GetFullPath($taskNewProcess.Path), $taskExecutable, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The created process path changed; cleanup was refused.'
    }
    if ($null -ne $taskExpectedStartTicks -and $taskNewProcess.StartTime.ToUniversalTime().Ticks -ne $taskExpectedStartTicks) {
        throw 'The created process identity changed; cleanup was refused.'
    }
    $taskNewProcess.Kill()
    if (!$taskNewProcess.WaitForExit(5000)) { throw 'The created test instance did not exit.' }
}

# CheckOnly verifies the build stamp without launching or changing startup registration.
& (Join-Path $PSScriptRoot 'run.ps1') -Configuration $Configuration -CheckOnly
if (!(Test-Path -LiteralPath $taskHelperScript -PathType Leaf) -or !(Test-Path -LiteralPath $taskPowerShell -PathType Leaf)) {
    throw 'The independent rescue helper is unavailable; no test application was started.'
}

foreach ($taskExistingProcess in @(Get-Process -Name 'NebulaLauncher.App' -ErrorAction SilentlyContinue)) {
    try { $taskExistingPath = [IO.Path]::GetFullPath($taskExistingProcess.Path) }
    catch { throw '无法确认已运行启动器的来源；请先从托盘退出所有启动器，再开始隔离测试。' }
    if ($taskExistingPath.StartsWith($taskRepoRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw '本项目启动器已在运行；请先从托盘退出，再开始隔离测试。'
    }
}

New-Item -ItemType Directory -Force -Path $taskDataRoot, $taskRescueRoot | Out-Null
Assert-NoReparsePath $taskDataRoot
Assert-NoReparsePath $taskRescueRoot
Assert-NoReparsePath $taskExecutable
$taskSessionId = [Guid]::NewGuid().ToString('D')
$taskReceiptPath = Join-Path $taskRescueRoot ($taskSessionId + '.json')
$taskReadyPath = Join-Path $taskRescueRoot ($taskSessionId + '.ready.json')

try {
    $taskAppArguments = '--background --data-dir ' + (ConvertTo-QuotedFileArgument $taskDataRoot)
    $taskNewProcess = Start-Process -FilePath $taskExecutable -ArgumentList $taskAppArguments -WindowStyle Hidden -PassThru
    $taskPinnedHandle = $taskNewProcess.Handle
    $taskStartUtc = $taskNewProcess.StartTime.ToUniversalTime()
    $taskExpectedStartTicks = $taskStartUtc.Ticks
    if (![string]::Equals([IO.Path]::GetFullPath($taskNewProcess.Path), $taskExecutable, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The launched process does not match the selected executable.'
    }
    $taskReceipt = [ordered]@{
        SchemaVersion = 1
        SessionId = $taskSessionId
        ProcessId = $taskNewProcess.Id
        StartTimeUtc = $taskStartUtc.ToString('o')
        ExecutablePath = $taskExecutable
        CreatedUtc = [DateTime]::UtcNow.ToString('o')
        SafetyTimeoutSeconds = $SafetyTimeoutSeconds
    }
    [IO.File]::WriteAllText($taskReceiptPath, ($taskReceipt | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    $taskHelperArguments = '-NoProfile -ExecutionPolicy Bypass -File ' + (ConvertTo-QuotedFileArgument $taskHelperScript) +
        ' -ReceiptPath ' + (ConvertTo-QuotedFileArgument $taskReceiptPath)
    $taskHelperProcess = Start-Process -FilePath $taskPowerShell -ArgumentList $taskHelperArguments -WindowStyle Hidden -PassThru
    $taskReadyWait = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $taskReadyPath -PathType Leaf)) {
        if ($taskNewProcess.HasExited) { throw '测试实例已退出，未开始锁定测试。' }
        if ($taskHelperProcess.HasExited) { throw '独立救援未能建立，已取消测试。' }
        if ($taskReadyWait.Elapsed.TotalSeconds -ge 10) { throw '独立救援未及时确认，已取消测试。' }
        Start-Sleep -Milliseconds 100
    }
    $taskReady = [IO.File]::ReadAllText($taskReadyPath) | ConvertFrom-Json
    if ($taskReady.SessionId -ne $taskSessionId -or $taskReady.ProcessId -ne $taskNewProcess.Id -or $taskReady.Status -ne 'armed' -or $taskHelperProcess.HasExited) {
        throw 'The rescue confirmation does not match this test instance.'
    }
    Write-Host "独立救援已就绪：测试启动器将在启动后 $SafetyTimeoutSeconds 秒内退出。"
    Write-Host '现在可按 Ctrl + Shift + L 进行测试；救援只结束本次隔离实例，不影响 Windows 锁屏。'
    Write-Host "隔离诊断目录：$(Join-Path $taskDataRoot 'logs')"
    Write-Host "救援记录：$taskReceiptPath"
}
catch {
    $taskFailure = $_.Exception.Message
    try { Stop-CreatedTestProcess }
    catch { throw "救援未建立，且测试实例未能确认退出。不要触发临时锁定；请退出测试启动器。原因：$taskFailure；清理：$($_.Exception.Message)" }
    throw "测试已取消，脚本创建的实例已退出：$taskFailure"
}
