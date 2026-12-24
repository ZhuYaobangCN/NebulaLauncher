param([string]$ScriptDirectory = $PSScriptRoot)

$ErrorActionPreference = 'Stop'
$taskScripts = @(Get-ChildItem -LiteralPath $ScriptDirectory -Filter '*.ps1' -File -Recurse)
if ($taskScripts.Count -eq 0) { throw 'No PowerShell scripts found for verification.' }
$taskStrictUtf8 = [Text.UTF8Encoding]::new($false, $true)
foreach ($taskScript in $taskScripts) {
    $taskBytes = [IO.File]::ReadAllBytes($taskScript.FullName)
    if ($taskBytes.Length -lt 3 -or $taskBytes[0] -ne 0xEF -or $taskBytes[1] -ne 0xBB -or $taskBytes[2] -ne 0xBF) {
        throw "UTF-8 BOM is required for Windows PowerShell: $($taskScript.FullName)"
    }
    $null = $taskStrictUtf8.GetString($taskBytes, 3, $taskBytes.Length - 3)
    $taskTokens = $null
    $taskParseErrors = $null
    [Management.Automation.Language.Parser]::ParseFile($taskScript.FullName, [ref]$taskTokens, [ref]$taskParseErrors) | Out-Null
    if ($taskParseErrors.Count -gt 0) { throw ($taskParseErrors | Out-String) }
}
Write-Output "PASS: $($taskScripts.Count) UTF-8 BOM scripts parsed by PowerShell $($PSVersionTable.PSVersion). No scripts executed."
