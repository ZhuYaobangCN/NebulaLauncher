param([string]$PreviewDirectory = 'work/icon-preview')
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use powershell -STA -File scripts/generate-app-icon.ps1.' }
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskSource = Join-Path $taskRoot 'src/NebulaLauncher.App/Assets/nebula-icon.xaml'
$taskOutput = Join-Path $taskRoot 'src/NebulaLauncher.App/Assets/nebula.ico'
$taskPreview = if ([IO.Path]::IsPathRooted($PreviewDirectory)) { $PreviewDirectory } else { Join-Path $taskRoot $PreviewDirectory }
[IO.Directory]::CreateDirectory($taskPreview) | Out-Null
$taskImage = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText($taskSource))
$taskSizes = @(16,24,32,48,64,128,256)
$taskPayloads = [Collections.Generic.List[byte[]]]::new()
foreach ($taskSize in $taskSizes) {
    $taskVisual = [Windows.Media.DrawingVisual]::new()
    $taskContext = $taskVisual.RenderOpen()
    $taskContext.PushTransform([Windows.Media.ScaleTransform]::new($taskSize / 256.0, $taskSize / 256.0))
    $taskContext.DrawDrawing($taskImage.Drawing)
    $taskContext.Pop()
    $taskContext.Close()
    $taskBitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($taskSize,$taskSize,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $taskBitmap.Render($taskVisual)
    $taskEncoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $taskEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskBitmap))
    $taskMemory = [IO.MemoryStream]::new()
    try {
        $taskEncoder.Save($taskMemory)
        $taskBytes = $taskMemory.ToArray()
        $taskPayloads.Add($taskBytes)
        [IO.File]::WriteAllBytes((Join-Path $taskPreview "nebula-$taskSize.png"), $taskBytes)
    } finally { $taskMemory.Dispose() }
}
$taskStream = [IO.MemoryStream]::new()
$taskWriter = [IO.BinaryWriter]::new($taskStream)
try {
    $taskWriter.Write([uint16]0); $taskWriter.Write([uint16]1); $taskWriter.Write([uint16]$taskSizes.Count)
    $taskOffset = 6 + 16 * $taskSizes.Count
    for ($taskIndex = 0; $taskIndex -lt $taskSizes.Count; $taskIndex++) {
        $taskDimension = if ($taskSizes[$taskIndex] -eq 256) { [byte]0 } else { [byte]$taskSizes[$taskIndex] }
        $taskWriter.Write($taskDimension); $taskWriter.Write($taskDimension); $taskWriter.Write([uint16]0)
        $taskWriter.Write([uint16]1); $taskWriter.Write([uint16]32)
        $taskWriter.Write([int]$taskPayloads[$taskIndex].Length); $taskWriter.Write([int]$taskOffset)
        $taskOffset += $taskPayloads[$taskIndex].Length
    }
    foreach ($taskBytes in $taskPayloads) { $taskWriter.Write([byte[]]$taskBytes) }
    $taskWriter.Flush(); [IO.File]::WriteAllBytes($taskOutput, $taskStream.ToArray())
} finally { $taskWriter.Dispose(); $taskStream.Dispose() }
Write-Output "Generated application icon with $($taskSizes -join ', ') pixel frames from the vector source."
