param(
    [string]$OutputPath = ''
)

$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $taskRoot 'src\NebulaLauncher.App\Assets\nebula-wallpaper.png'
}

Add-Type -ReferencedAssemblies @('System.Drawing') -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class NebulaWallpaperGenerator
{
    public static void Generate(string outputPath, int width, int height)
    {
        var pixels = new byte[width * height * 4];

        for (int y = 0; y < height; y++)
        {
            double ny = (y / (double)(height - 1)) * 2.0 - 1.0;
            double aspect = width / (double)height;
            for (int x = 0; x < width; x++)
            {
                double nx = ((x / (double)(width - 1)) * 2.0 - 1.0) * aspect;

                // Subtle deep-space base gradient
                double radial = Math.Sqrt(nx * nx + ny * ny);
                double baseR = Lerp(6.0, 12.0, Clamp01(1.0 - radial * 0.58));
                double baseG = Lerp(11.0, 23.0, Clamp01(1.0 - radial * 0.54));
                double baseB = Lerp(22.0, 42.0, Clamp01(1.0 - radial * 0.50));

                // Organic diagonal cosmic ribbon passing gracefully behind center
                double diag = nx * 0.52 + ny * 0.85;
                double along = nx * 0.85 - ny * 0.52;
                double warp1 = Fbm(nx * 1.45 + 3.1, ny * 1.45 - 1.7, 5);
                double warp2 = Fbm(nx * 2.75 - 4.3 + warp1 * 0.9, ny * 2.75 + 2.4 - warp1 * 0.7, 5);
                double band = Math.Exp(-Math.Pow((diag + (warp1 - 0.5) * 0.85) * 1.65, 2.0));
                double core = Math.Exp(-Math.Pow(radial * 1.38, 2.0));
                double cloud = band * SmoothStep(0.28, 0.86, warp2);

                // Teal-cyan central nebula glow
                double cyanGlow = core * (0.48 + 0.52 * warp2) + cloud * 0.78 * Math.Exp(-Math.Pow(along * 0.72, 2.0));
                // Subtle indigo outer dust cloud
                double dustNoise = Fbm(nx * 1.9 - 7.2, ny * 1.9 + 5.8, 4);
                double indigoGlow = Math.Exp(-Math.Pow((radial - 0.55) * 1.45, 2.0)) * SmoothStep(0.35, 0.85, dustNoise) * 0.65;

                // Warm gold-amber filament near lower-left / upper-right wisps
                double wispNoise = Fbm(nx * 3.4 + 9.4, ny * 3.4 - 6.1, 4);
                double warmWisp = Math.Exp(-Math.Pow((diag - 0.14 + (warp1 - 0.5) * 0.55) * 3.4, 2.0)) *
                                  SmoothStep(0.54, 0.90, wispNoise) *
                                  Math.Exp(-Math.Pow(along * 0.95, 2.0));

                // Faint orbital ring hairlines echoing Nebula's honeycomb & radar aesthetic
                double ringDist1 = Math.Abs(radial - 0.42);
                double ringDist2 = Math.Abs(radial - 0.78);
                double ring = (Math.Exp(-Math.Pow(ringDist1 / 0.0022, 2.0)) * 0.30 +
                               Math.Exp(-Math.Pow(ringDist2 / 0.0025, 2.0)) * 0.18) *
                              (0.45 + 0.55 * Math.Sin(Math.Atan2(ny, nx) * 6.0 + 0.5));

                double r = baseR + cyanGlow * 24.0 + indigoGlow * 22.0 + warmWisp * 42.0 + ring * 26.0;
                double g = baseG + cyanGlow * 76.0 + indigoGlow * 34.0 + warmWisp * 38.0 + ring * 52.0;
                double b = baseB + cyanGlow * 96.0 + indigoGlow * 72.0 + warmWisp * 26.0 + ring * 64.0;

                // Gentle vignette to keep outer edges restful and legible
                double vignette = 1.0 - SmoothStep(0.85, 2.15, radial) * 0.32;
                r *= vignette;
                g *= vignette;
                b *= vignette;

                // Subtle 1-LSB deterministic dithering to prevent dark gradient banding
                double dither = (Hash(x, y, 17) - 0.5) * 0.75;
                int offset = (y * width + x) * 4;
                pixels[offset]     = ClampByte(b + dither);
                pixels[offset + 1] = ClampByte(g + dither);
                pixels[offset + 2] = ClampByte(r + dither);
                pixels[offset + 3] = 255;
            }
        }

        // Deterministic starfield (crisp pinpoint stars + subtle halos)
        var rng = new Random(20261225);
        for (int i = 0; i < 420; i++)
        {
            double sx = rng.NextDouble() * (width - 8) + 4;
            double sy = rng.NextDouble() * (height - 8) + 4;
            double mag = Math.Pow(rng.NextDouble(), 3.2);
            double radius = 0.75 + mag * 1.9;
            double intensity = 0.22 + mag * 0.78;
            double tint = rng.NextDouble();
            double sr = tint < 0.2 ? 245 : (tint < 0.75 ? 195 : 150);
            double sg = tint < 0.2 ? 225 : (tint < 0.75 ? 236 : 228);
            double sb = tint < 0.2 ? 198 : 252;

            DrawStar(pixels, width, height, sx, sy, radius, intensity, sr, sg, sb, mag > 0.72);
        }

        using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
        {
            var rect = new Rectangle(0, 0, width, height);
            var data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            bitmap.Save(outputPath, ImageFormat.Png);
        }
    }

    private static void DrawStar(byte[] pixels, int width, int height, double cx, double cy, double radius, double intensity, double sr, double sg, double sb, bool flare)
    {
        int extent = (int)Math.Ceiling(radius * (flare ? 6.5 : 3.2));
        int minX = Math.Max(0, (int)Math.Floor(cx - extent));
        int maxX = Math.Min(width - 1, (int)Math.Ceiling(cx + extent));
        int minY = Math.Max(0, (int)Math.Floor(cy - extent));
        int maxY = Math.Min(height - 1, (int)Math.Ceiling(cy + extent));

        for (int y = minY; y <= maxY; y++)
        {
            double dy = y - cy;
            for (int x = minX; x <= maxX; x++)
            {
                double dx = x - cx;
                double d2 = dx * dx + dy * dy;
                double falloff = Math.Exp(-d2 / (radius * radius * 0.95));
                if (flare)
                {
                    double cross = Math.Exp(-Math.Abs(dx) * 0.42 - Math.Abs(dy) * 1.9) +
                                   Math.Exp(-Math.Abs(dy) * 0.42 - Math.Abs(dx) * 1.9);
                    falloff = Math.Max(falloff, cross * 0.42);
                }
                double alpha = falloff * intensity;
                if (alpha < 0.004) continue;
                int offset = (y * width + x) * 4;
                pixels[offset]     = ClampByte(pixels[offset]     + sb * alpha);
                pixels[offset + 1] = ClampByte(pixels[offset + 1] + sg * alpha);
                pixels[offset + 2] = ClampByte(pixels[offset + 2] + sr * alpha);
            }
        }
    }

    private static double Fbm(double x, double y, int octaves)
    {
        double sum = 0.0;
        double amp = 0.5;
        double freq = 1.0;
        double norm = 0.0;
        for (int i = 0; i < octaves; i++)
        {
            sum += ValueNoise(x * freq, y * freq, i * 31 + 7) * amp;
            norm += amp;
            freq *= 2.03;
            amp *= 0.5;
        }
        return sum / norm;
    }

    private static double ValueNoise(double x, double y, int seed)
    {
        int x0 = (int)Math.Floor(x);
        int y0 = (int)Math.Floor(y);
        double fx = x - x0;
        double fy = y - y0;
        double u = fx * fx * (3.0 - 2.0 * fx);
        double v = fy * fy * (3.0 - 2.0 * fy);

        double n00 = Hash(x0, y0, seed);
        double n10 = Hash(x0 + 1, y0, seed);
        double n01 = Hash(x0, y0 + 1, seed);
        double n11 = Hash(x0 + 1, y0 + 1, seed);

        return Lerp(Lerp(n00, n10, u), Lerp(n01, n11, u), v);
    }

    private static double Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) / 16777215.0;
        }
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3.0 - 2.0 * t);
    }

    private static double Lerp(double a, double b, double t) { return a + (b - a) * t; }
    private static double Clamp01(double v) { return v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v); }
    private static byte ClampByte(double v) { return (byte)(v < 0.0 ? 0 : (v > 255.0 ? 255 : Math.Round(v))); }
}
'@

$taskDirectory = Split-Path -Parent $OutputPath
if (!(Test-Path -LiteralPath $taskDirectory -PathType Container)) {
    New-Item -ItemType Directory -Force -Path $taskDirectory | Out-Null
}
[NebulaWallpaperGenerator]::Generate($OutputPath, 1920, 1080)
Write-Output "Generated original MIT-licensed default wallpaper: $OutputPath (1920x1080)"
