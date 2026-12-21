using System.Globalization;
using LaserIA.Core.Settings;
using SkiaSharp;

namespace LaserIA.Cam.Raster;

public sealed record SpotOptimizationResult(
    double RecommendedLinesPerMm,
    double LineIntervalMm,
    int RecommendedMaxSpeedMmMin,
    int RecommendedYAccelMmSec2,
    double DetailScore01,
    string Reasoning);

public static class SpotAndKinematicsOptimizer
{
    public static SpotOptimizationResult Optimize(
        byte[]? imageBytes,
        string? materialNameOrCategory,
        MachineProfile machine)
    {
        double spot = Math.Clamp(machine.LaserSpotMm > 0 ? machine.LaserSpotMm : 0.08, 0.03, 0.30);
        int safeAccel = Math.Clamp(machine.SafeDualYMaxAccelMmSec2 > 0 ? machine.SafeDualYMaxAccelMmSec2 : 400, 100, 3000);
        double detailScore = imageBytes is { Length: > 0 } ? EstimateDetailScore(imageBytes) : 0.5;

        string mat = (materialNameOrCategory ?? string.Empty).Trim().ToLowerInvariant();
        double intervalMm;
        int maxSpeed;
        string matNote;

        if (mat.Contains("ardósia") || mat.Contains("ardosia") || mat.Contains("slate") ||
            mat.Contains("inox") || mat.Contains("metal") || mat.Contains("alumin") ||
            mat.Contains("vidro") || mat.Contains("glass") || mat.Contains("azulejo") || mat.Contains("ceram"))
        {
            // Hard inorganic materials absorb cleanly without charring -> exploit full 0.08mm spot resolution
            intervalMm = Math.Max(spot, detailScore > 0.55 ? spot : spot * 1.15);
            maxSpeed = Math.Min(machine.MaxSpeedMmMin, 2400);
            matNote = "Material rígido/mineral: aproveita resolução máxima do spot fino sem carbonização.";
        }
        else if (mat.Contains("couro") || mat.Contains("leather") || mat.Contains("papel") ||
                 mat.Contains("kraft") || mat.Contains("cortica") || mat.Contains("cortiça"))
        {
            intervalMm = Math.Max(spot * 1.45, detailScore > 0.6 ? 0.115 : 0.135);
            maxSpeed = Math.Min(machine.MaxSpeedMmMin, 4200);
            matNote = "Material sensível ao calor: passo aberto evita queima excessiva nas bordas.";
        }
        else if (mat.Contains("acrilico") || mat.Contains("acrílico") || mat.Contains("acrylic"))
        {
            intervalMm = Math.Max(spot * 1.2, detailScore > 0.6 ? 0.095 : 0.11);
            maxSpeed = Math.Min(machine.MaxSpeedMmMin, 3400);
            matNote = "Acrílico: passo equilibrado para acabamento fosco uniforme.";
        }
        else
        {
            // MDF / Pinus / Plywood / Wood default: avoid heat overlap that chars softwood
            intervalMm = detailScore > 0.65 ? Math.Max(0.105, spot * 1.3)
                : detailScore < 0.30 ? Math.Max(0.135, spot * 1.65)
                : Math.Max(0.12, spot * 1.5);
            maxSpeed = Math.Min(machine.MaxSpeedMmMin, 3800);
            matNote = "Madeira/MDF: passo térmico seguro evita carbonização por sobreposição excessiva do feixe de 0,08 mm.";
        }

        // Prevent dual-Y motor ringing by clamping high raster speed to machine safe envelope
        if (safeAccel <= 450)
            maxSpeed = Math.Min(maxSpeed, 4000);

        intervalMm = Math.Round(Math.Clamp(intervalMm, 0.05, 0.30), 3);
        double linesPerMm = Math.Round(Math.Clamp(1.0 / intervalMm, 3.0, 18.0), 1);

        string reasoning = string.Format(
            CultureInfo.InvariantCulture,
            "{0} Detalhe da arte: {1:0}% → {2:0.0} L/mm (passo {3:0.###} mm), vel. máx. {4} mm/min e aceleração Y ($121) ≤ {5} mm/s².",
            matNote, detailScore * 100.0, linesPerMm, intervalMm, maxSpeed, safeAccel);

        return new SpotOptimizationResult(linesPerMm, intervalMm, maxSpeed, safeAccel, Math.Round(detailScore, 3), reasoning);
    }

    public static double EstimateDetailScore(byte[] imageBytes)
    {
        try
        {
            using var bmp = SKBitmap.Decode(imageBytes);
            if (bmp == null) return 0.5;
            int w = Math.Min(bmp.Width, 160);
            int h = Math.Max(2, (int)Math.Round(w * (bmp.Height / (double)Math.Max(1, bmp.Width))));
            using var scaled = bmp.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            if (scaled == null) return 0.5;

            var px = scaled.Pixels;
            double gradSum = 0.0;
            int count = 0;
            for (int y = 1; y < h - 1; y++)
            {
                for (int x = 1; x < w - 1; x++)
                {
                    double l = Luma(px[y * w + (x - 1)]);
                    double r = Luma(px[y * w + (x + 1)]);
                    double u = Luma(px[(y - 1) * w + x]);
                    double d = Luma(px[(y + 1) * w + x]);
                    gradSum += Math.Sqrt((r - l) * (r - l) + (d - u) * (d - u));
                    count++;
                }
            }
            if (count == 0) return 0.5;
            double meanGrad = gradSum / count;
            return Math.Clamp(meanGrad / 60.0, 0.0, 1.0);
        }
        catch
        {
            return 0.5;
        }
    }

    private static double Luma(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
}
