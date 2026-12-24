param(
    [switch]$Demo,
    [string]$DataDirectory,
    [switch]$NoCenterCursor,
    [switch]$Background,
    [switch]$CheckOnly,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskExecutable = Join-Path $taskRoot "src/NebulaLauncher.App/bin/$Configuration/net10.0-windows/NebulaLauncher.App.exe"
if (!(Test-Path -LiteralPath $taskExecutable)) { throw 'Build the project first: ./scripts/build.ps1' }
$taskAssembly = Join-Path (Split-Path -Parent $taskExecutable) 'NebulaLauncher.App.dll'
if (!(Test-Path -LiteralPath $taskAssembly)) { throw 'Application assembly is missing. Rebuild before starting.' }
$taskVersion = (Get-Item -LiteralPath $taskAssembly).VersionInfo.ProductVersion
$taskGit = Get-Command git -ErrorAction SilentlyContinue
if ($taskGit -and (Test-Path -LiteralPath (Join-Path $taskRoot '.git'))) {
    $taskRevision = & $taskGit.Source -C $taskRoot rev-parse HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $taskVersion -notlike "*+$taskRevision") {
        throw "所选 $Configuration 程序与当前源码提交不一致。请先执行 ./scripts/build.ps1 -Configuration $Configuration；不要用旧程序重复测试锁定。"
    }
}
$taskBuildTime = (Get-Item -LiteralPath $taskAssembly).LastWriteTimeUtc
$taskNewerSource = Get-ChildItem -LiteralPath (Join-Path $taskRoot 'src') -Recurse -File |
    Where-Object { $_.Extension -in '.cs','.xaml','.csproj','.lua','.png','.ico' -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.LastWriteTimeUtc -gt $taskBuildTime } |
    Select-Object -First 1
if ($taskNewerSource) { throw "源码在 $Configuration 构建之后有更新，请先重新构建。" }
Write-Host "启动目标：$taskExecutable"
Write-Host "构建版本：$Configuration · $taskVersion"
if ($CheckOnly) { return }
$taskArguments = @()
if ($Demo) { $taskArguments += '--demo' }
if ($NoCenterCursor) { $taskArguments += '--no-center-cursor' }
if ($Background) { $taskArguments += '--background' }
if ($DataDirectory) { $taskArguments += @('--data-dir', [IO.Path]::GetFullPath($DataDirectory)) }
& $taskExecutable @taskArguments
