param([string]$OutputDirectory = 'packaging/windows/assets')
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use powershell -STA -File scripts/generate-installer-art.ps1.' }
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskOutput = if ([IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $taskRoot $OutputDirectory }
[IO.Directory]::CreateDirectory($taskOutput) | Out-Null
$taskIcon = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText((Join-Path $taskRoot 'src/NebulaLauncher.App/Assets/nebula-icon.xaml')))

function Write-Artwork {
    param([string]$Name, [int]$Width, [int]$Height, [scriptblock]$Draw)
    $taskVisual = [Windows.Media.DrawingVisual]::new()
    $taskContext = $taskVisual.RenderOpen()
    try { & $Draw $taskContext } finally { $taskContext.Close() }
    $taskBitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($Width, $Height, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $taskBitmap.Render($taskVisual)
    $taskEncoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $taskEncoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($taskBitmap))
    $taskStream = [IO.File]::Create((Join-Path $taskOutput $Name))
    try { $taskEncoder.Save($taskStream) } finally { $taskStream.Dispose() }
}

function Write-BrandText {
    param($Context, [string]$Text, [double]$Size, [double]$Y, [string]$Color)
    $taskText = [Windows.Media.FormattedText]::new($Text, [Globalization.CultureInfo]::InvariantCulture,
        [Windows.FlowDirection]::LeftToRight, [Windows.Media.Typeface]::new('Segoe UI'), $Size,
        [Windows.Media.BrushConverter]::new().ConvertFromString($Color), 1.0)
    $Context.DrawText($taskText, [Windows.Point]::new((656 - $taskText.Width) / 2, $Y))
}

# Four times Inno Setup's 164:314 sidebar ratio; text remains independent of installer localization.
Write-Artwork 'wizard-sidebar.png' 656 1256 {
    param($Context)
    $taskBackground = [Windows.Media.LinearGradientBrush]::new(
        [Windows.Media.ColorConverter]::ConvertFromString('#11273D'),
        [Windows.Media.ColorConverter]::ConvertFromString('#14172B'), 70)
    $Context.DrawRectangle($taskBackground, $null, [Windows.Rect]::new(0, 0, 656, 1256))
    $taskPen = [Windows.Media.Pen]::new([Windows.Media.BrushConverter]::new().ConvertFromString('#243C53'), 2)
    foreach ($taskCell in @(@(75, 815), @(200, 890), @(325, 815), @(450, 890), @(575, 815), @(75, 965), @(200, 1040), @(325, 965), @(450, 1040), @(575, 965), @(75, 1115), @(325, 1115), @(575, 1115))) {
        $taskGeometry = [Windows.Media.StreamGeometry]::new()
        $taskBuilder = $taskGeometry.Open()
        try {
            for ($taskIndex = 0; $taskIndex -lt 6; $taskIndex++) {
                $taskAngle = ($taskIndex * 60) * [Math]::PI / 180
                $taskPoint = [Windows.Point]::new($taskCell[0] + 82 * [Math]::Cos($taskAngle), $taskCell[1] + 82 * [Math]::Sin($taskAngle))
                if ($taskIndex -eq 0) { $taskBuilder.BeginFigure($taskPoint, $false, $true) }
                else { $taskBuilder.LineTo($taskPoint, $true, $false) }
            }
        } finally { $taskBuilder.Close() }
        $Context.DrawGeometry($null, $taskPen, $taskGeometry)
    }
    $Context.DrawImage($taskIcon, [Windows.Rect]::new(184, 202, 288, 288))
    Write-BrandText $Context 'NEBULA' 62 538 '#EDF6FC'
    Write-BrandText $Context 'L A U N C H E R' 28 623 '#91B9CF'
    $taskAccent = [Windows.Media.Pen]::new([Windows.Media.BrushConverter]::new().ConvertFromString('#58CCD8'), 4)
    $Context.DrawLine($taskAccent, [Windows.Point]::new(298, 704), [Windows.Point]::new(358, 704))
}
Write-Artwork 'wizard-mark.png' 256 256 {
    param($Context)
    $Context.DrawImage($taskIcon, [Windows.Rect]::new(8, 8, 240, 240))
}
Write-Output 'Generated installer sidebar and mark from the application vector icon.'
