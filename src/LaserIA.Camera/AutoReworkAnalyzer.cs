using System.Globalization;
using System.Text;
using LaserIA.Core.GCode;
using SkiaSharp;

namespace LaserIA.Camera;

public sealed record ReworkRegion(
    double MinXMm,
    double MinYMm,
    double MaxXMm,
    double MaxYMm,
    double DarknessScore01,
    string Reason);

public sealed record AutoReworkResult(
    bool NeedsRework,
    int FailedCellCount,
    int ReworkSegmentCount,
    List<ReworkRegion> FailedRegions,
    string ReworkGCode,
    string Summary);

public static class AutoReworkAnalyzer
{
    public static AutoReworkResult AnalyzeAndGenerateRework(
        byte[] postJobRectifiedImageBytes,
        GCodeDocument executedDoc,
        double bedWidthMm,
        double bedHeightMm,
        double cellSizeMm = 4.0,
        double minDarknessRatio = 0.25,
        double powerBoostFactor = 1.12,
        double speedFactor = 0.85)
    {
        var burnSegs = executedDoc.Segments
            .Where(s => s.Kind is SegmentKind.Engrave or SegmentKind.Cut && s.Power01 > 0.01)
            .ToList();

        if (burnSegs.Count == 0 || !executedDoc.DrawingBounds.IsValid)
            return new(false, 0, 0, new(), string.Empty, "Nenhum segmento gravado no documento para inspecionar.");

        using var bmp = SKBitmap.Decode(postJobRectifiedImageBytes);
        if (bmp == null)
            return new(false, 0, 0, new(), string.Empty, "Não foi possível decodificar a foto de inspeção da câmera.");

        double cell = Math.Clamp(cellSizeMm, 1.5, 25.0);
        int w = bmp.Width, h = bmp.Height;
        var pixels = bmp.Pixels;
        double pxPerMmX = w / Math.Max(1.0, bedWidthMm);
        double pxPerMmY = h / Math.Max(1.0, bedHeightMm);

        // Estimate unburned background material luminance from image percentiles (75th percentile = typical bare MDF/wood)
        var lumas = new List<byte>(Math.Min(pixels.Length, 4000));
        int stride = Math.Max(1, pixels.Length / 4000);
        for (int i = 0; i < pixels.Length; i += stride)
        {
            var c = pixels[i];
            lumas.Add((byte)((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000));
        }
        lumas.Sort();
        double baseMaterialLuma = Math.Max(40.0, lumas[(int)(lumas.Count * 0.80)]);

        // Bucket expected burning segments into grid cells
        var cellMap = new Dictionary<(int Cx, int Cy), List<RenderSegment>>();
        foreach (var seg in burnSegs)
        {
            double midX = (seg.X1 + seg.X2) * 0.5;
            double midY = (seg.Y1 + seg.Y2) * 0.5;
            int cx = (int)Math.Floor(midX / cell);
            int cy = (int)Math.Floor(midY / cell);
            var key = (cx, cy);
            if (!cellMap.TryGetValue(key, out var list))
                cellMap[key] = list = new();
            list.Add(seg);
        }

        var failedRegions = new List<ReworkRegion>();
        var reworkSegs = new HashSet<RenderSegment>();

        foreach (var ((cx, cy), segs) in cellMap)
        {
            double minX = cx * cell, maxX = minX + cell;
            double minY = cy * cell, maxY = minY + cell;

            int px0 = Math.Clamp((int)Math.Floor(minX * pxPerMmX), 0, w - 1);
            int px1 = Math.Clamp((int)Math.Ceiling(maxX * pxPerMmX), px0 + 1, w);
            int py0 = Math.Clamp((int)Math.Floor((bedHeightMm - maxY) * pxPerMmY), 0, h - 1);
            int py1 = Math.Clamp((int)Math.Ceiling((bedHeightMm - minY) * pxPerMmY), py0 + 1, h);

            double darkSum = 0.0;
            double minLuma = 255.0;
            int samples = 0;
            for (int py = py0; py < py1; py++)
            {
                for (int px = px0; px < px1; px++)
                {
                    var c = pixels[py * w + px];
                    double lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000.0;
                    darkSum += lum;
                    if (lum < minLuma) minLuma = lum;
                    samples++;
                }
            }

            if (samples == 0) continue;
            // Use blend of darkest mark and cell average so thin vector cut lines aren't drowned out by bare background
            double effLuma = minLuma * 0.65 + (darkSum / samples) * 0.35;
            double darknessRatio = Math.Clamp((baseMaterialLuma - effLuma) / baseMaterialLuma, 0.0, 1.0);

            if (darknessRatio < minDarknessRatio)
            {
                failedRegions.Add(new ReworkRegion(
                    Math.Round(minX, 2), Math.Round(minY, 2), Math.Round(maxX, 2), Math.Round(maxY, 2),
                    Math.Round(darknessRatio, 3),
                    $"Queima insuficiente ({darknessRatio * 100:0}% contraste vs mín {minDarknessRatio * 100:0}%)"));
                foreach (var s in segs) reworkSegs.Add(s);
            }
        }

        if (failedRegions.Count == 0)
            return new(false, 0, 0, failedRegions, string.Empty, "Inspeção visual aprovada — todas as áreas gravadas/cortadas atingiram bom contraste!");

        int maxPwm = Math.Max(1, executedDoc.MaxPwmReference);
        int baseFeed = 1200;
        if (executedDoc.TotalLaserDistanceMm > 0 && executedDoc.EstimatedDuration.TotalMinutes > 0.01)
            baseFeed = (int)Math.Clamp(executedDoc.TotalLaserDistanceMm / executedDoc.EstimatedDuration.TotalMinutes, 100, 10000);
        int reworkFeed = Math.Max(60, (int)Math.Round(baseFeed * Math.Clamp(speedFactor, 0.4, 1.0)));

        var sb = new StringBuilder();
        sb.AppendLine(string.Format(
            CultureInfo.InvariantCulture,
            "; === LaserIA Auto-Rework Cirúrgico ({0} regiões, {1} segmentos, vel {2} mm/min, +potência {3:0}%) ===",
            failedRegions.Count, reworkSegs.Count, reworkFeed, (powerBoostFactor - 1.0) * 100.0));
        sb.AppendLine("G90");
        sb.AppendLine("G21");
        sb.AppendLine("M5 S0");
        sb.AppendLine($"F{reworkFeed}");

        foreach (var s in reworkSegs)
        {
            int sVal = Math.Clamp((int)Math.Round(s.Power01 * maxPwm * Math.Clamp(powerBoostFactor, 1.0, 1.5)), 1, maxPwm);
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G0 X{0:0.###} Y{1:0.###} S0", s.X1, s.Y1));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} S{1}", s.Kind == SegmentKind.Cut ? "M3" : "M4", sVal));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "G1 X{0:0.###} Y{1:0.###}", s.X2, s.Y2));
            sb.AppendLine("M5 S0");
        }

        string summary = $"Detectadas {failedRegions.Count} célula(s) fracas/falhas ({reworkSegs.Count} segmentos). G-code cirúrgico pronto com alinhamento original preservado.";
        return new(true, failedRegions.Count, reworkSegs.Count, failedRegions, sb.ToString(), summary);
    }
}
